namespace WiredScreen.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (MttVddRestartSession.Handles(args))
            return MttVddRestartSession.RunHelperAsync(args).GetAwaiter().GetResult();

        if (MttVddAdminAction.Handles(args))
            return MttVddAdminAction.RunElevated(args);

        if (VirtualDisplayRecoveryHelper.HandlesWatch(args))
            return VirtualDisplayRecoveryHelper.RunWatch(args);

        if (VirtualDisplayRecoveryHelper.HandlesRecoverOnly(args))
            return VirtualDisplayRecoveryHelper.RunRecoverOnlyCore("LOGIN_RECOVERY_ONLY");

        if (VirtualDisplayRecoveryHelper.HandlesRecoverDisplays(args))
        {
            var recoveryApp = new System.Windows.Application();
            recoveryApp.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/WiredScreen.App;component/Themes/LightTheme.xaml", UriKind.Absolute)
            });
            recoveryApp.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/WiredScreen.App;component/Themes/Controls.xaml", UriKind.Absolute)
            });
            ThemeManager.ApplyTheme(ThemeManager.LoadSavedPreference());
            return recoveryApp.Run(new EmergencyRecoveryWindow());
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
