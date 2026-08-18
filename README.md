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

InputGhost uses Input Director's `IDCmd.exe` utility to determine whether keyboard and mouse control is currently local or has moved to another computer.

---

## Configuration

### Input Director

In Input Director's **Security** settings, enable:

> **Allow Integration Extensions**

This allows InputGhost to query Input Director's current state through `IDCmd.exe`.

### InputGhost

After launching InputGhost, open its system tray menu and select **Configure**.

Set:

- the path to Input Director's `IDCmd.exe`, located inside the Input Director installation folder;
- the global InputGhost hotkey used to toggle the current application's **Foreground / Steam Overlay** profile.

InputGhost stores its configuration in:

```text
%LOCALAPPDATA%\InputGhost\config.json
```

---

## Per-Application Profiles

Foreground protection is used by default and requires no per-game configuration.

If a particular game works better with the Steam Overlay strategy:

1. Run the game.
2. Make sure the game is the active application.
3. Press the configured InputGhost hotkey.
4. InputGhost will assign the **Steam Overlay** profile to that executable.

Pressing the hotkey again while the same game is active removes the Overlay profile and returns it to the default **Foreground** behavior.

Alternatively, the profile can be changed from the InputGhost tray menu after the application has been detected.

Profiles are associated with the application's executable name.

---

## Steam Overlay Setup

InputGhost uses **F18** to trigger the Steam Overlay strategy.

Steam must therefore be configured so that the corresponding overlay action can be triggered using `F18`.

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
