using Android.Content.Res;
using Android.Runtime;

namespace ObdLogger.App;

/// <summary>Chooses the language before anything is shown or said, also when only the service or the daily check runs.</summary>
[Application]
public sealed class Program(IntPtr handle, JniHandleOwnership transfer) : Application(handle, transfer)
{
    public override void OnCreate()
    {
        base.OnCreate();
        Choose();
    }

    /// <summary>The first language of the device; the application's own default leaves out one it has no resources for, such as Slovak.</summary>
    static void Choose() => Say.Use(Resources.System!.Configuration!.Locales!.Get(0)!.Language!);

    public override void OnConfigurationChanged(Configuration config)
    {
        base.OnConfigurationChanged(config);
        Choose();
    }
}
