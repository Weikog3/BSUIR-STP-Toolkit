using System.Windows.Media;

namespace GostDiagramGenerator;

public sealed class TextMetrics
{
    private readonly GlyphTypeface _glyph;
    public string FontPath { get; }

    public TextMetrics(string fontPath)
    {
        FontPath = fontPath;
        _glyph = new GlyphTypeface(new Uri(fontPath));
    }

    public double MeasureWidth(string text, double fontSizePx)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        double sum = 0;
        foreach (char ch in text)
        {
            if (_glyph.CharacterToGlyphMap.TryGetValue(ch, out ushort glyphIndex))
            {
                sum += _glyph.AdvanceWidths[glyphIndex];
            }
            else
            {
                // Fallback estimate for rare symbols
                sum += 0.55;
            }
        }
        return sum * fontSizePx;
    }

    public double MeasureMaxLineWidth(IEnumerable<string> lines, double fontSizePx)
    {
        double max = 0;
        foreach (var l in lines)
        {
            double w = MeasureWidth(l, fontSizePx);
            if (w > max) max = w;
        }
        return max;
    }

    public void LayoutUmlBox(UmlBox box, double x, double y, double minWidth = 0, double fontSize = 13.0, double padX = 10.0)
    {
        box.FontSize = fontSize;
        box.LineHeight = Math.Round(fontSize * 1.24, 1);
        double headerFont = fontSize + 1.0;

        double maxW = MeasureWidth(box.Name, headerFont);
        if (!string.IsNullOrEmpty(box.Stereotype))
            maxW = Math.Max(maxW, MeasureWidth(box.Stereotype, fontSize - 0.5));
        maxW = Math.Max(maxW, MeasureMaxLineWidth(box.Attributes, fontSize));
        maxW = Math.Max(maxW, MeasureMaxLineWidth(box.Methods, fontSize));

        box.W = Math.Max(minWidth, Math.Ceiling(maxW + padX * 2 + 4));
        box.X = x;
        box.Y = y;

        bool hasStereo = !string.IsNullOrEmpty(box.Stereotype);
        box.HeaderH = hasStereo ? Math.Round(headerFont * 2.15 + 6, 1) : Math.Round(headerFont * 1.55 + 4, 1);

        box.ShowAttrSection = box.Attributes.Count > 0;
        box.ShowMethSection = box.Methods.Count > 0;

        if (box.IsEnum)
        {
            box.ShowAttrSection = true;
            box.ShowMethSection = false;
            box.AttrH = box.Attributes.Count * box.LineHeight + 8;
            box.MethH = 0;
        }
        else
        {
            box.AttrH = box.ShowAttrSection ? box.Attributes.Count * box.LineHeight + 8 : 0;
            box.MethH = box.ShowMethSection ? box.Methods.Count * box.LineHeight + 8 : 0;
        }

        box.H = box.HeaderH + box.AttrH + box.MethH;
    }
}
