# InputGhost

A lightweight Windows utility designed to prevent games running on your primary gaming PC from receiving unwanted keyboard and mouse input while you are controlling another PC through **Input Director**.

## The Problem

In a dual-PC setup, Input Director allows the same keyboard and mouse to control multiple Windows computers.

When moving control from the gaming PC to another machine, however, some games may continue to react to mouse or keyboard input.

Simply blocking input at the Windows level is not a viable solution: **Input Director itself needs to receive that input in order to forward it to the other PC.**

InputGhost therefore takes a different approach.

Instead of blocking the physical input devices, it temporarily prevents the game from remaining the active input target while control is on another computer.

> [!WARNING]
> This project was developed with **heavy use of AI/LLM-assisted code generation**.
>
> The core idea and workaround behind InputGhost, however, are human-designed. See [AI-Assisted Development](#-ai-assisted-development) for details.

---

## How It Works

InputGhost monitors the current Input Director state and detects when control moves away from or returns to the gaming PC.

By default, when control leaves the gaming PC, InputGhost temporarily redirects the Windows foreground state to an invisible window. When control returns, the previously active game or application is restored.

This approach works particularly well with **borderless fullscreen games** and avoids globally blocking keyboard or mouse input.

### Steam Overlay Mode

Some games or fullscreen configurations do not behave correctly with foreground redirection.

For these applications, InputGhost provides an alternative **Steam Overlay** strategy.

Applications can be individually configured to use the Steam Overlay instead of the default foreground method.

The policy is intentionally simple:

| Application profile | Protection method |
| --- | --- |
| No profile | Foreground |
| Steam Overlay | Steam Overlay |

**Foreground is always the default.** Steam Overlay is used only for applications that explicitly require it.

InputGhost communicates directly with Input Director through a persistent Windows named pipe. It queries the current focus location without repeatedly launching `IDCmd.exe`, and uses the same connection to send the configured Steam Overlay shortcut to the local Director (gaming PC).

The protection method is selected when control leaves the gaming PC and remains unchanged until control returns. Switching between remote PCs does not toggle the overlay again.

---

## Requirements

- Windows with Input Director installed and running on the gaming PC.
- Input Director's **Allow Integration Extensions** option enabled.
- .NET 8 Desktop Runtime for framework-dependent builds (.NET 8 SDK when building from source).
- Steam with its in-game overlay enabled if using the optional Steam Overlay mode.

---

## Configuration

### Input Director

In Input Director's **Security** settings, enable:

> **Allow Integration Extensions**

This enables the integration interface used by InputGhost. No `IDCmd.exe` path or manual executable configuration is required.

### InputGhost

After launching InputGhost, open its system tray menu and select **Settings**.

Set:

- **Hotkey to switch mode:** the global InputGhost shortcut used to toggle an application's **Foreground / Steam Overlay** profile;
- **Steam Overlay hotkey:** the shortcut InputGhost sends to Steam when entering or leaving a remote session in Overlay mode. The default is `F18`, but you can configure another supported key or key combination.

Click **Save** to apply the settings. These are two separate shortcuts: the first changes the application's profile, while the second triggers Steam's overlay.

InputGhost stores its configuration in:

```text
%LOCALAPPDATA%\InputGhost\config.json
```

Existing application profiles and the global profile hotkey are retained when upgrading from an earlier configuration. If the Steam Overlay hotkey is not present in the configuration, it defaults to `F18`.

### System Tray

The tray menu lets you enable or disable InputGhost, change the detected application's protection profile, open Settings or exit. While the tray menu is open, InputGhost pauses monitoring and profile updates to avoid interfering with menu interaction.

---

## Per-Application Profiles

Foreground protection is used by default and requires no per-game configuration.

If a particular game works better with the Steam Overlay strategy:

1. Run the game.
2. Make sure the game is the active application.
3. Press the configured InputGhost hotkey.
4. InputGhost will assign the **Steam Overlay** profile to that executable.

Pressing the hotkey again while the same game is active removes the Overlay profile and returns it to the default **Foreground** behavior.

Alternatively, open the InputGhost tray menu and check or uncheck **Use Steam Overlay for this application**. The menu displays the last switched application (or the detected foreground application if no previous switch has been recorded).

Profiles are associated with the application's executable name.

---

## Steam Overlay Setup

InputGhost uses **F18 by default**, but the Steam Overlay shortcut is now configurable independently of the profile-switching hotkey.

1. Make sure the Steam Overlay is enabled for the game.
2. In Steam's in-game settings, choose the shortcut you want to use to open and close the overlay.
3. Open InputGhost's **Settings** and set **Steam Overlay hotkey** to the same shortcut (for example, `Shift + Tab`). The **F18** button resets the field to its default.
4. Save the settings and enable the Steam Overlay profile for the game.

When control moves away from the gaming PC, InputGhost sends the configured shortcut to the local Director through Input Director's integration interface. When control returns, it sends the shortcut again to close the overlay. It does not use a Windows keyboard simulation call to trigger the overlay.

This mode is intended as a fallback for games where changing the foreground window is undesirable, particularly with certain fullscreen configurations.

---

## Why Not Just Block Input?

Because doing so would also break the software that makes the dual-PC setup possible.

Blocking keyboard and mouse input globally would prevent Input Director from receiving the input it needs to forward to the secondary PC.

InputGhost instead changes **which application receives foreground input**, while leaving the physical keyboard and mouse available to Input Director.

In simplified form:

```text
Keyboard / Mouse
       |
       +-------------> Input Director -------------> Secondary PC
       |
       +----X--------> Game on Gaming PC
```

The goal is to keep the game running normally while preventing it from reacting to input intended for the other computer.

---

## Known Limitations

InputGhost relies on Windows foreground-window behavior, which can vary between games, graphics APIs and fullscreen implementations.

The default Foreground method works well with many borderless fullscreen games, but some titles may require the Steam Overlay profile.

Games using unusual input handling, anti-cheat systems, exclusive fullscreen behavior or custom raw-input implementations may behave differently.

The direct named-pipe integration relies on an undocumented internal Input Director protocol. Compatibility may change with future Input Director releases, and some keys may not be supported by its shortcut format. If communication fails, InputGhost resets the connection and attempts to reconnect during subsequent monitoring cycles. The Steam Overlay mode also depends on the game supporting the overlay and Steam using the matching shortcut.

InputGhost deliberately avoids more invasive approaches:

- no DLL injection;
- no modification of the game process;
- no kernel driver;
- no low-level input blocking or filtering.

---

## 🤖 AI-Assisted Development

InputGhost was created using **AI-assisted code generation**.
The project has been driven through human-defined requirements, feature design, hardware testing, debugging, validation and repeated iteration, while the source code itself was generated with AI assistance.
This is disclosed for transparency. AI-generated code may contain bugs, incorrect assumptions, security issues or platform-specific problems, so **code review and contributions from experienced developers are especially welcome**.

---

# Support

If you find this useful and would like to support the idea, time,
software testing and experimentation behind the project

☕ [Buy Me a Coffee](https://buymeacoffee.com/dovere)

---

# 📄 License

InputGhost is licensed under the **GNU Affero General Public License v3.0
(AGPL-3.0)**.

You are free to use, study, modify and redistribute InputGhost under the
terms of the AGPL-3.0.

If you modify and distribute the software, or operate a modified version
in circumstances covered by the AGPL network-use provisions, you must
make the corresponding source code available as required by the license.

See the [`LICENSE`](LICENSE) file for the complete license terms.

Third-party projects, libraries and components remain subject to their
respective licenses.

---
## Disclaimer

InputGhost is an independent project and is not affiliated with **Input Director, Steam, Valve, or Microsoft**.
