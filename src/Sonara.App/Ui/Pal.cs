using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Sonara.App.Ui;

/// <summary>Colori dell'app (scuro come nel riferimento grafico, oppure chiaro).</summary>
public static class Pal
{
    public static bool Light { get; private set; }
    public static SolidColorBrush Bg = null!, Side = null!, Panel = null!, Card = null!, Hover = null!, Line = null!;
    public static SolidColorBrush Text = null!, Sub = null!, Accent = null!, OnAccent = null!, Red = null!, Transparent = null!;
    public static Color AccentColor;

    private static SolidColorBrush B(string hex)
    {
        var h = hex.TrimStart('#');
        byte a = 255; var i = 0;
        if (h.Length == 8) { a = Convert.ToByte(h[..2], 16); i = 2; }
        return new SolidColorBrush(Color.FromArgb(a, Convert.ToByte(h.Substring(i, 2), 16), Convert.ToByte(h.Substring(i + 2, 2), 16), Convert.ToByte(h.Substring(i + 4, 2), 16)));
    }

    public static void Init(bool light)
    {
        Light = light;
        if (!light)
        {
            Bg = B("#000000"); Side = B("#0F0F16"); Panel = B("#0F0F16"); Card = B("#1A1A26"); Hover = B("#242432"); Line = B("#242432");
            Text = B("#F3F3F7"); Sub = B("#A9A9BC");
        }
        else
        {
            Bg = B("#E4E4EA"); Side = B("#FFFFFF"); Panel = B("#FFFFFF"); Card = B("#FFFFFF"); Hover = B("#E3E3E8"); Line = B("#D8D8DE");
            Text = B("#111114"); Sub = B("#5E5E69");
        }
        Accent = B(light ? "#0284C7" : "#38BDF8"); OnAccent = B(light ? "#FFFFFF" : "#06121A"); Red = B("#E5484D"); Transparent = new SolidColorBrush(Colors.Transparent);
        AccentColor = light ? Color.FromArgb(255, 0x02, 0x84, 0xC7) : Color.FromArgb(255, 0x38, 0xBD, 0xF8);
    }
}
