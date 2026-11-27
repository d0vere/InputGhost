using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace InputGhost
{
    // Aggiunge la hotkey Steam alle Settings senza modificare ConfigForm.cs
    // o ConfigForm.Designer.cs, che possono variare tra le versioni.
    public partial class ConfigForm
    {
        private TextBox? steamOverlayHotkeyBox;
        private Label? steamOverlayHotkeyLabel;
        private Button? steamOverlayResetButton;

        public int SelectedSteamOverlayModifiers { get; private set; }
        public int SelectedSteamOverlayKey { get; private set; } = 0x81; // F18

        public void PrepareSteamOverlaySettings(AppConfig currentConfig)
        {
            if (steamOverlayHotkeyBox != null)
                return;

            SelectedSteamOverlayModifiers = currentConfig.SteamOverlayModifiers & 0x0007;
            SelectedSteamOverlayKey = currentConfig.SteamOverlayKey is >= 1 and <= 255
                ? currentConfig.SteamOverlayKey : 0x81;

            // Inserisce il campo appena sopra i pulsanti Save/Cancel, senza
            // dipendere dalla disposizione esatta degli altri controlli.
            var actionButtons = Controls.OfType<Button>()
                .Where(button =>
                    button.Name.Equals("btnSave", StringComparison.OrdinalIgnoreCase) ||
                    button.Name.Equals("btnCancel", StringComparison.OrdinalIgnoreCase) ||
                    ReferenceEquals(AcceptButton, button) ||
                    ReferenceEquals(CancelButton, button))
                .ToArray();

            int insertTop = actionButtons.Length > 0
                ? actionButtons.Min(button => button.Top)
                : ClientSize.Height;
            const int additionalHeight = 76;

            // Sposta soltanto gli elementi situati da questa quota in giu'.
            foreach (Control control in Controls)
            {
                if (control.Top >= insertTop)
                    control.Top += additionalHeight;
            }
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + additionalHeight);

            steamOverlayHotkeyLabel = new Label
            {
                Name = "lblSteamOverlayHotkey",
                Text = "Steam Overlay hotkey:",
                AutoSize = true,
                Location = new Point(15, insertTop + 4)
            };

            int resetWidth = 67;
            int gap = 6;
            int editWidth = Math.Max(100, ClientSize.Width - 30 - resetWidth - gap);
            steamOverlayHotkeyBox = new TextBox
            {
                Name = "txtSteamOverlayHotkey",
                ReadOnly = true,
                ShortcutsEnabled = false,
                Location = new Point(15, insertTop + 26),
                Size = new Size(editWidth, 23),
                TabIndex = 5
            };
            steamOverlayHotkeyBox.PreviewKeyDown += SteamOverlayHotkeyBox_PreviewKeyDown;
            steamOverlayHotkeyBox.KeyDown += SteamOverlayHotkeyBox_KeyDown;

            steamOverlayResetButton = new Button
            {
                Name = "btnResetSteamOverlayHotkey",
                Text = "F18",
                Location = new Point(15 + editWidth + gap, insertTop + 25),
                Size = new Size(resetWidth, 25),
                TabIndex = 6
            };
            steamOverlayResetButton.Click += (_, _) =>
            {
                SelectedSteamOverlayModifiers = 0;
                SelectedSteamOverlayKey = 0x81;
                UpdateSteamOverlayHotkeyText();
            };

            Controls.Add(steamOverlayHotkeyLabel);
            Controls.Add(steamOverlayHotkeyBox);
            Controls.Add(steamOverlayResetButton);
            UpdateSteamOverlayHotkeyText();
        }

        private void SteamOverlayHotkeyBox_PreviewKeyDown(object? sender, PreviewKeyDownEventArgs e)
        {
            // Tab e Shift+Tab devono essere catturabili come scorciatoie Steam,
            // anziche' spostare il focus tra i controlli del form.
            if (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Escape)
                e.IsInputKey = true;
        }

        private void SteamOverlayHotkeyBox_KeyDown(object? sender, KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;

            // Da sola, la pressione di CTRL/ALT/SHIFT non configura una scorciatoia.
            if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey ||
                e.KeyCode == Keys.Menu || e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin)
                return;

            int key = (int)e.KeyCode;
            if (key < 1 || key > 255)
                return;

            SelectedSteamOverlayKey = key;
            SelectedSteamOverlayModifiers = (e.Control ? 0x0002 : 0) |
                                            (e.Alt ? 0x0001 : 0) |
                                            (e.Shift ? 0x0004 : 0);
            UpdateSteamOverlayHotkeyText();
        }

        private void UpdateSteamOverlayHotkeyText()
        {
            if (steamOverlayHotkeyBox == null)
                return;

            var text = string.Empty;
            if ((SelectedSteamOverlayModifiers & 0x0002) != 0) text += "CTRL + ";
            if ((SelectedSteamOverlayModifiers & 0x0001) != 0) text += "ALT + ";
            if ((SelectedSteamOverlayModifiers & 0x0004) != 0) text += "SHIFT + ";
            steamOverlayHotkeyBox.Text = text + ((Keys)SelectedSteamOverlayKey).ToString();
        }
    }
}
