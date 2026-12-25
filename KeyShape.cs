using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace KeyFraps
{
    // Rounded = 0, damit aeltere settings.json (ohne Shape) ihr Aussehen behalten.
    public enum KeyShape
    {
        Rounded = 0,
        Rectangle = 1,
        Circle = 2,
    }

    internal static class KeyShapes
    {
        public static readonly (KeyShape shape, string name)[] All =
        {
            (KeyShape.Rounded, "Abgerundet"),
            (KeyShape.Rectangle, "Rechteck"),
            (KeyShape.Circle, "Kreis"),
        };

        // Neue Formen: Enum-Wert + Eintrag in All + case hier ergaenzen.
        // Kreis fuellt das Rechteck (bei ungleicher Breite/Hoehe entsteht eine Ellipse).
        public static GraphicsPath CreatePath(KeyShape shape, RectangleF r)
        {
            var path = new GraphicsPath();
            switch (shape)
            {
                case KeyShape.Rectangle:
                    path.AddRectangle(r);
                    break;
                case KeyShape.Circle:
                    path.AddEllipse(r);
                    break;
                default:
                    float radius = r.Width > r.Height * 1.3f ? r.Height / 2f : Math.Min(r.Width, r.Height) * 0.28f;
                    float d = radius * 2;
                    path.AddArc(r.X, r.Y, d, d, 180, 90);
                    path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                    path.CloseFigure();
                    break;
            }
            return path;
        }
    }
}
