namespace WiredScreen.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (MttVddRestartSession.Handles(args))
            return MttVddRestartSession.RunHelperAsync(args).GetAwaiter().GetResult();

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
