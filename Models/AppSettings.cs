namespace edgeNotes.Models;

public enum AppTheme
{
    Dark,
    Light
}

public enum BackdropEffect
{
    None,
    Acrylic,
    Mica
}

public enum AppLanguage
{
    Turkish,
    English
}

public sealed class AppSettings
{
    public double WindowLeft { get; set; } = -1; // -1 = auto position top-right
    public double WindowTop { get; set; } = -1;
    public double WindowWidth { get; set; } = 320;
    public double WindowHeight { get; set; } = 420;
    public double Opacity { get; set; } = 0.88;
    public AppTheme Theme { get; set; } = AppTheme.Light;
    public BackdropEffect Backdrop { get; set; } = BackdropEffect.Acrylic;
    public AppLanguage Language { get; set; } = AppLanguage.Turkish;
    public bool IsLocked { get; set; } = false;
    public bool IsAlwaysOnTop { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
}
