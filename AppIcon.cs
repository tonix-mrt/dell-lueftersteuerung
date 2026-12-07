using System.Drawing;
using System.Reflection;

namespace DellLuefter;

/// <summary>Lädt Logo und Icons aus den eingebetteten Ressourcen.</summary>
internal static class AppIcon
{
    private static Stream? Res(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream("DellLuefter." + name);

    private static Icon LoadIcon(int size)
    {
        try
        {
            using var s = Res("app.ico");
            if (s != null) return new Icon(s, new Size(size, size));
        }
        catch { }
        return SystemIcons.Application;
    }

    public static Icon Large { get; } = LoadIcon(32);
    public static Icon Small { get; } = LoadIcon(16);

    public static Image? Logo
    {
        get
        {
            try
            {
                using var s = Res("logo128.png");
                return s == null ? null : new Bitmap(Image.FromStream(s));
            }
            catch { return null; }
        }
    }
}
