// Experimental interoperability client for the undocumented Input Director
// integration endpoint. Tested protocol from IDPipeProbe v3.1 (Nov 2026).
// Queries only FocusLocation (method 6); never changes control or settings.
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace InputGhost
{
    internal sealed class InputDirectorPipeClient : IDisposable
    {
        private const string PipeName = "InputDirector_EndPointIntegrationv1";
        private const uint InterfaceHash = 0x7D551D74;
        private const int HeaderSize = 32;
        private const int MaxFrameSize = 65536;
        private const ushort QueryFocusLocationMethod = 6;

        private static readonly byte[] Request = MakeRequest();
        private static readonly byte[] RequestLength = { 0x20, 0x00, 0x00, 0x00 };
        private NamedPipeClientStream? pipe;

        // Called by exactly one dedicated InputGhost monitor thread.
        // The same named-pipe connection is kept for subsequent queries.
        public string QueryFocusLocation(TimeSpan timeout)
        {
            using var cancellation = new CancellationTokenSource(timeout);
            try
            {
                return QueryCoreAsync(cancellation.Token).GetAwaiter().GetResult();
            }
            catch
            {
                Reset(); // a timed-out or corrupt transport must not be reused
                throw;
            }
        }

        private async Task<string> QueryCoreAsync(CancellationToken token)
        {
            if (pipe == null || !pipe.IsConnected)
            {
                var newPipe = new NamedPipeClientStream(
                    ".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await newPipe.ConnectAsync(token).ConfigureAwait(false);
                    newPipe.ReadMode = PipeTransmissionMode.Message; // Windows-only
                    pipe = newPipe;
                }
                catch
                {
                    newPipe.Dispose();
                    throw;
                }
            }

            // The wire format has a 4-byte LE frame length followed by the RPC body.
            // Two writes match the original IDCmd transport and the successful probe.
            var active = pipe ?? throw new IOException("Pipe non disponibile.");
            await active.WriteAsync(RequestLength, token).ConfigureAwait(false);
            await active.WriteAsync(Request, token).ConfigureAwait(false);
            await active.FlushAsync(token).ConfigureAwait(false);

            byte[] prefix = new byte[4];
            await ReadExactlyAsync(active, prefix, token).ConfigureAwait(false);
            int frameLength = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            if (frameLength < HeaderSize || frameLength > MaxFrameSize)
                throw new IOException($"Dimensione RPC inattesa: {frameLength}.");

            byte[] frame = new byte[frameLength];
            await ReadExactlyAsync(active, frame, token).ConfigureAwait(false);
            return ParseFocusResponse(frame);
        }

        private static byte[] MakeRequest()
        {
            var frame = new byte[HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0), 0x8F01E62A);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), 0xBA9001D3);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), 0x01FE73C4);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(12), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(16), HeaderSize);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(20), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(24), InterfaceHash);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(28), QueryFocusLocationMethod);
            return frame;
        }

        private static async Task ReadExactlyAsync(Stream source, Memory<byte> output, CancellationToken token)
        {
            int offset = 0;
            while (offset < output.Length)
            {
                int count = await source.ReadAsync(output[offset..], token).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException("Il server ha chiuso la Named Pipe.");
                offset += count;
            }
        }

        private static string ParseFocusResponse(byte[] frame)
        {
            if (frame.Length < HeaderSize ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(0, 4)) != 0x8F01E62A ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4, 4)) != 0xBA9001D3 ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8, 4)) != 0x01FE73C4 ||
                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(12, 2)) != 1 ||
                BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(16, 4)) != frame.Length ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(24, 4)) != InterfaceHash ||
                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(28, 2)) != QueryFocusLocationMethod)
                throw new IOException("Header RPC non riconosciuto.");

            ReadOnlySpan<byte> arg0 = ReadArgument(frame, HeaderSize, out int secondOffset);
            ReadOnlySpan<byte> arg1 = ReadArgument(frame, secondOffset, out int afterArgs);
            if (afterArgs != frame.Length || arg0.Length != 4 || arg1.Length % 2 != 0)
                throw new IOException("Formato degli argomenti RPC inatteso.");

            int code = BinaryPrimitives.ReadInt32LittleEndian(arg0);
            string clientName = Encoding.Unicode.GetString(arg1).TrimEnd('\0');
            return code switch
            {
                1 => "LOCAL",
                2 when !string.IsNullOrWhiteSpace(clientName) => clientName,
                3 => "MIRRORED",
                _ => throw new IOException($"FocusLocation non riconosciuto: {code}.")
            };
        }

        private static ReadOnlySpan<byte> ReadArgument(byte[] frame, int offset, out int next)
        {
            if (offset < 0 || frame.Length - offset < 12)
                throw new IOException("Argomento RPC incompleto.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(offset, 4));
            if (length < 12 || length > frame.Length - offset)
                throw new IOException("Lunghezza argomento RPC inattesa.");
            next = checked(offset + (int)length);
            return frame.AsSpan(offset + 12, (int)length - 12);
        }

        // Protocollo IDCmd sendKeys (ricostruito dal binario caricato):
        // IDRPC_EndPointIntegration metodo 9, argomenti:
        //   1) sequenza UTF-16LE terminata da NUL
        //   2) target int32 (2 = Director)
        //   3) nome client UTF-16LE terminato da NUL (vuoto per Director)
        // E' una API INTERNA NON DOCUMENTATA: validare su Windows.
        // Questa funzione deve essere chiamata solamente dal thread monitor.
        public void SendKeysToDirector(string formattedSequence, TimeSpan timeout)
        {
            if (string.IsNullOrWhiteSpace(formattedSequence))
                throw new ArgumentException("Sequenza tasti vuota.", nameof(formattedSequence));
            using var cancellation = new CancellationTokenSource(timeout);
            try
            {
                SendKeysCoreAsync(formattedSequence, cancellation.Token).GetAwaiter().GetResult();
            }
            catch
            {
                Reset();
                throw;
            }
        }

        private async Task SendKeysCoreAsync(string formattedSequence, CancellationToken token)
        {
            if (pipe == null || !pipe.IsConnected)
            {
                var newPipe = new NamedPipeClientStream(
                    ".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await newPipe.ConnectAsync(token).ConfigureAwait(false);
                    newPipe.ReadMode = PipeTransmissionMode.Message;
                    pipe = newPipe;
                }
                catch
                {
                    newPipe.Dispose();
                    throw;
                }
            }

            byte[] request = MakeSendKeysRequest(formattedSequence);
            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(prefix, request.Length);
            var active = pipe ?? throw new IOException("Pipe non disponibile.");
            await active.WriteAsync(prefix, token).ConfigureAwait(false);
            await active.WriteAsync(request, token).ConfigureAwait(false);
            await active.FlushAsync(token).ConfigureAwait(false);

            byte[] incomingPrefix = new byte[4];
            await ReadExactlyAsync(active, incomingPrefix, token).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(incomingPrefix);
            if (length < HeaderSize || length > MaxFrameSize)
                throw new IOException($"Dimensione risposta SendKeys inattesa: {length}.");
            var response = new byte[length];
            await ReadExactlyAsync(active, response, token).ConfigureAwait(false);
            ParseSendKeysResponse(response);
        }

        private static byte[] MakeSendKeysRequest(string formattedSequence)
        {
            if (formattedSequence.Length > 512)
                throw new ArgumentException("Sequenza troppo lunga.", nameof(formattedSequence));
            byte[] keys = Encoding.Unicode.GetBytes(formattedSequence + "\0");
            byte[] director = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(director, 2);
            byte[] noClientName = Encoding.Unicode.GetBytes("\0");
            int total = checked(HeaderSize + 12 + keys.Length + 12 + 4 + 12 + noClientName.Length);
            var frame = new byte[total];
            Buffer.BlockCopy(Request, 0, frame, 0, HeaderSize);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(16, 4), total);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(28, 2), 9);

            int position = HeaderSize;
            AppendArgument(frame, ref position, keys);
            AppendArgument(frame, ref position, director);
            AppendArgument(frame, ref position, noClientName);
            if (position != total)
                throw new IOException("Dimensione del frame SendKeys incoerente.");
            return frame;
        }

        private static void AppendArgument(byte[] frame, ref int position, byte[] value)
        {
            // Il trasporto IDCmd riserva un header argomento di 12 byte:
            // 4 byte lunghezza totale + 8 byte metadati a zero nelle richieste.
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(position, 4), 12 + value.Length);
            position += 12;
            value.AsSpan().CopyTo(frame.AsSpan(position, value.Length));
            position += value.Length;
        }

        private static void ParseSendKeysResponse(byte[] frame)
        {
            if (frame.Length < HeaderSize ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(0, 4)) != 0x8F01E62A ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4, 4)) != 0xBA9001D3 ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8, 4)) != 0x01FE73C4 ||
                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(12, 2)) != 1 ||
                BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(16, 4)) != frame.Length ||
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(24, 4)) != InterfaceHash ||
                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(28, 2)) != 9)
                throw new IOException("Header risposta SendKeys non valido.");

            // La funzione proxy IDCmd restituisce un IntResult (0 errore,
            // 1 successo, 2 errore lato server) e un secondo int diagnostico.
            ReadOnlySpan<byte> statusBytes = ReadArgument(frame, HeaderSize, out int secondOffset);
            ReadOnlySpan<byte> detailBytes = ReadArgument(frame, secondOffset, out int endOffset);
            if (endOffset != frame.Length || statusBytes.Length != 4 || detailBytes.Length != 4)
                throw new IOException("Formato risposta SendKeys inatteso.");
            int status = BinaryPrimitives.ReadInt32LittleEndian(statusBytes);
            int detail = BinaryPrimitives.ReadInt32LittleEndian(detailBytes);
            if (status != 1)
                throw new IOException($"Input Director ha rifiutato SendKeys: status={status}, dettaglio={detail}.");
        }

        public void Reset()
        {
            var old = pipe;
            pipe = null;
            old?.Dispose();
        }

        public void Dispose() => Reset();
    }
}
