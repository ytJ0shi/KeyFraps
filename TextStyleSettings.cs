using System.Drawing;
using System.Text.Json.Serialization;

namespace KeyFraps
{
    // Darstellung eines Textelements (Tastenname bzw. CPS-Zahl).
    public sealed class TextStyleSettings
    {
        public bool Visible { get; set; } = true;
        public bool Bold { get; set; }
        public bool Italic { get; set; }

        // Schriftfamilie; null/leer = Smooch Sans (eingebettet, bisheriges Aussehen)
        public string FontName { get; set; }

        // 0 keiner, 1 Schatten, 2 Kontur
        public int TextEffect { get; set; }

        // Snapping auf feste Positionen innerhalb der Taste
        public int HAlign { get; set; } = 1; // 0 links, 1 mitte, 2 rechts
        public int VAlign { get; set; } = 1; // 0 oben, 1 mitte, 2 unten

        // Feinjustierung in Basis-Pixeln (wird mit der Gesamtgroesse skaliert)
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }

        public int ColorArgb { get; set; } = Color.FromArgb(235, 255, 255, 255).ToArgb();

        [JsonIgnore] public Color Color => Color.FromArgb(ColorArgb);

        public static TextStyleSettings DefaultLabel() => new()
        {
            HAlign = 1,
            VAlign = 1,
            ColorArgb = Color.FromArgb(235, 255, 255, 255).ToArgb(),
        };

        public static TextStyleSettings DefaultCps() => new()
        {
            HAlign = 1,
            VAlign = 2,
            ColorArgb = Color.FromArgb(210, 255, 255, 255).ToArgb(),
        };
    }
}
