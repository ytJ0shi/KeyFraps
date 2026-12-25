using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KeyFraps
{
    // Schriften fuer die Textebenen: eingebettete Google Fonts (SIL OFL, siehe Fonts/OFL-*.txt) plus alle in Windows
    // installierten. Die FontFamily-Objekte benutzt nur der Overlay-Thread; die Einstellungen brauchen nur die Namen.
    internal static class FontCatalog
    {
        public const string DefaultName = "Smooch Sans";

        // Anzeigename -> eingebettete Dateien (Regular zuerst, optional Bold im selben Schriftschnitt-Satz)
        public static readonly (string Name, string[] Files)[] Bundled =
        {
            ("Smooch Sans", new[] { "SmoochSans.ttf" }),
            ("Rajdhani", new[] { "Rajdhani-Medium.ttf" }),
            ("Orbitron", new[] { "Orbitron.ttf" }),
            ("Exo 2", new[] { "Exo2.ttf" }),
            ("Russo One", new[] { "RussoOne-Regular.ttf" }),
            ("Bebas Neue", new[] { "BebasNeue-Regular.ttf" }),
            ("Oxanium", new[] { "Oxanium.ttf" }),
            ("Chakra Petch", new[] { "ChakraPetch-Regular.ttf", "ChakraPetch-Bold.ttf" }),
            ("Teko", new[] { "Teko.ttf" }),
        };

        private static readonly object Gate = new();
        private static readonly Dictionary<string, FontFamily> Families = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<PrivateFontCollection> Collections = new(); // muessen am Leben bleiben

        public static bool IsBundled(string name) => Bundled.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

        // Fuer das Dropdown: installierte Schriften (ohne die eingebetteten Namen), alphabetisch.
        // Einmal pro Prozess ermittelt (die Aufzaehlung kostet beim Oeffnen der Einstellungen spuerbar Zeit).
        private static readonly Lazy<List<string>> InstalledCache = new(LoadInstalled);

        public static List<string> InstalledNames() => new List<string>(InstalledCache.Value);

        private static List<string> LoadInstalled()
        {
            try
            {
                using var ifc = new InstalledFontCollection();
                return ifc.Families.Select(f => f.Name)
                    .Where(n => !IsBundled(n))
                    .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        // Familie zu einem Namen (eingebettet oder installiert); null, wenn nicht verfuegbar.
        public static FontFamily Resolve(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) name = DefaultName;
            lock (Gate)
            {
                if (Families.TryGetValue(name, out FontFamily hit)) return hit;
                FontFamily fam = null;
                foreach (var (n, files) in Bundled)
                {
                    if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                    {
                        fam = LoadBundled(files);
                        break;
                    }
                }
                if (fam == null && !IsBundled(name))
                {
                    try { fam = new FontFamily(name); }
                    catch { fam = null; } // Schrift nicht (mehr) installiert
                }
                Families[name] = fam;
                return fam;
            }
        }

        private static FontFamily LoadBundled(string[] files)
        {
            try
            {
                var pfc = new PrivateFontCollection();
                foreach (string file in files)
                {
                    using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KeyFraps.Fonts." + file);
                    if (stream == null) continue;
                    byte[] data = new byte[stream.Length];
                    stream.ReadExactly(data);
                    IntPtr ptr = Marshal.AllocCoTaskMem(data.Length);
                    try
                    {
                        Marshal.Copy(data, 0, ptr, data.Length);
                        pfc.AddMemoryFont(ptr, data.Length);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(ptr);
                    }
                }
                if (pfc.Families.Length == 0)
                {
                    pfc.Dispose();
                    return null;
                }
                Collections.Add(pfc);
                return pfc.Families[0];
            }
            catch
            {
                return null;
            }
        }
    }
}
