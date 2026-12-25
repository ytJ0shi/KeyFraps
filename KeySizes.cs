using System;

namespace KeyFraps
{
    // Vordefinierte Tastengroessen (Basis-Einheiten, Standardtaste 42x42, Abstand 7).
    internal static class KeySizes
    {
        public static readonly (string name, float w, float h)[] All =
        {
            ("Normale Taste (1u) 42×42", 42, 42),
            ("1,25u 54×42", 54, 42),
            ("1,5u (Tab) 66×42", 66, 42),
            ("1,75u (Caps) 77×42", 77, 42),
            ("2u (Backspace) 91×42", 91, 42),
            ("2,25u (Enter/Shift) 103×42", 103, 42),
            ("2,75u (Shift rechts) 128×42", 128, 42),
            ("Leertaste 136×32", 136, 32),
            ("Maustaste 70×42", 70, 42),
            ("Kompakt 32×32", 32, 32),
        };

        public const string CustomName = "Benutzerdefiniert";

        // Index des passenden Presets, sonst All.Length (= "Benutzerdefiniert").
        public static int IndexOf(float w, float h)
        {
            for (int i = 0; i < All.Length; i++)
                if (Math.Abs(All[i].w - w) < 0.5f && Math.Abs(All[i].h - h) < 0.5f) return i;
            return All.Length;
        }
    }
}
