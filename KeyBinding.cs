using System;

namespace KeyFraps
{
    // Eine einzelne anzeigbare Taste/Maustaste: welcher virtuelle Tastencode
    // abgefragt wird (GetAsyncKeyState), Beschriftung, Position/Groesse
    // (unskalierte Basis-Koordinaten) und ob sie aktuell sichtbar ist.
    public sealed class KeyBinding
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Label { get; set; } = "?";
        public int VkCode { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; } = 42f;
        public float Height { get; set; } = 42f;
        public KeyShape Shape { get; set; } = KeyShape.Rounded;
        public bool Visible { get; set; } = true;

        // Eigene Farben (ARGB) nur fuer diese Taste; null = globale Farbe. Ueberschriebene Farben werden nicht animiert.
        public int? IdleArgb { get; set; }
        public int? ActiveArgb { get; set; }
    }

    // Lesbare Namen fuer VK-Codes ohne eigene Bindung (Statistik zaehlt alle Tasten).
    // Tastaturnamen kommen von Windows (GetKeyNameText, passend zum Layout, z.B. "Rücktaste"), gecacht.
    internal static class KeyNames
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetKeyNameText(int lParam, System.Text.StringBuilder lpString, int cchSize);

        private static readonly System.Collections.Generic.Dictionary<int, string> Cache = new();

        public static string Name(int vk)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(vk, out string n)) return n;
                n = Resolve(vk);
                Cache[vk] = n;
                return n;
            }
        }

        private static string Resolve(int vk)
        {
            switch (vk)
            {
                case 0x01: return "LMB";
                case 0x02: return "RMB";
                case 0x04: return "MMB";
                case 0x05: return "Maus 4";
                case 0x06: return "Maus 5";
            }
            try
            {
                uint sc = MapVirtualKey((uint)vk, 0); // MAPVK_VK_TO_VSC
                if (sc != 0)
                {
                    // Erweiterte Tasten (Pfeile, Einfg/Entf, Pos1/Ende, Bild, rechte Strg/Alt, Num-Teilen, Win, Menue),
                    // sonst liefert Windows die Namen der Ziffernblock-Doppelbelegung.
                    bool ext = vk is (>= 0x21 and <= 0x2E) or 0x6F or 0x90 or 0xA3 or 0xA5 or 0x5B or 0x5C or 0x5D;
                    var sb = new System.Text.StringBuilder(64);
                    if (GetKeyNameText((int)((sc << 16) | (ext ? 1u << 24 : 0u)), sb, sb.Capacity) > 0)
                    {
                        string s = sb.ToString();
                        // Windows liefert oft GROSSBUCHSTABEN ("RÜCK") -> "Rück"; Einzelzeichen gross ("Ä")
                        var ti = System.Globalization.CultureInfo.CurrentCulture.TextInfo;
                        return s.Length == 1 ? s.ToUpperInvariant() : ti.ToTitleCase(ti.ToLower(s));
                    }
                }
            }
            catch
            {
            }
            return $"VK {vk:X2}";
        }
    }
}
