using Android.Bluetooth;
using Android.Content;
using Android.Media;
using Android.Speech.Tts;

namespace ObdLogger.App;

/// <summary>Begins to wait for the car after the device was switched on or the application updated.</summary>
[BroadcastReceiver(Exported = true)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced, "android.intent.action.QUICKBOOT_POWERON", "com.htc.intent.action.QUICKBOOT_POWERON"])]
public sealed class SwitchedOn : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent) => RecordingService.StartAuto(context!.ApplicationContext!);
}

/// <summary>Signs that somebody has just got into the car: the phone joined the car's radio, or a charger or the ignition gave it power.</summary>
sealed class Nudges : BroadcastReceiver
{
    readonly Context context;
    readonly Action hurry;

    public Nudges(Context context, Action hurry)
    {
        (this.context, this.hurry) = (context, hurry);
        var filter = new IntentFilter(Intent.ActionPowerConnected);
        filter.AddAction(BluetoothDevice.ActionAclConnected);
        filter.AddAction(BluetoothAdapter.ActionStateChanged);
        filter.AddAction(Intent.ActionScreenOn);
        context.RegisterReceiver(this, filter);
    }

    // The adapter's own connection is announced too; there is no pause to shorten then.
    public override void OnReceive(Context? c, Intent? intent)
    {
        if (RecordingService.Waiting && !RecordingService.AdapterAnswers) hurry();
    }

    public new void Dispose()
    {
        context.UnregisterReceiver(this);
        base.Dispose();
    }
}

/// <summary>Says a warning aloud. A device without a voice of the language stays with the sound of the notification.</summary>
sealed class Speaker : Java.Lang.Object, TextToSpeech.IOnInitListener
{
    readonly TextToSpeech voice;
    readonly Queue<string> waiting = [];
    bool? speaks;

    public Speaker(Context context) => voice = new TextToSpeech(context, this);

    public void OnInit(OperationResult status)
    {
        lock (waiting)
        {
            speaks = status == OperationResult.Success && voice.SetLanguage(Say.Language == "cs" ? new Java.Util.Locale("cs", "CZ") : Java.Util.Locale.English) >= LanguageAvailableResult.Available;
            if (speaks == true)
                // Navigation is what music gives way to.
                voice.SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.AssistanceNavigationGuidance)!.SetContentType(AudioContentType.Speech)!.Build());
            while (waiting.TryDequeue(out var text)) Speak(text);
        }
    }

    public void Tell(string text)
    {
        lock (waiting) if (speaks is null) waiting.Enqueue(text); else Speak(text);
    }

    void Speak(string text)
    {
        if (speaks == true) voice.Speak(Say.With($"Warning. {text}."), QueueMode.Add, null, text);
    }

    public new void Dispose()
    {
        voice.Shutdown();
        base.Dispose();
    }
}
