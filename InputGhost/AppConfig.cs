using System;
using System.Collections.Generic;

namespace InputGhost
{
    public sealed class AppConfig
    {
        public int HotkeyModifiers { get; set; }
        public int HotkeyKey { get; set; }
        public int SteamOverlayModifiers { get; set; }
        public int SteamOverlayKey { get; set; } = 0x81; // F18


        // Only exceptions need to be stored. Absence of a profile means Foreground mode.
        public Dictionary<string, string> ApplicationProfiles { get; set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
