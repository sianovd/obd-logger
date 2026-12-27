namespace ObdLogger;

/// <summary>What to look at first for a stored fault code or a failed self-test: the cheap and likely before the expensive.</summary>
public static class Advice
{
    static string Ignition => Say.It("First the spark plug, its lead and the coil, then the injector. If it misfires only on LPG, then the gas injector.");
    static string Catalyst => Say.It("Do not buy a catalyst right away. First deal with misfires and exhaust leaks, then compare both sensors.");
    static string Lean => Say.It("Look for false air in the intake and an exhaust leak before the sensor, then check the fuel pressure.");
    static string Rich => Say.It("Check the air filter, the injectors and the front sensor.");
    static string Front => Say.It("Check the connector and the cable of the front sensor and the exhaust before it for leaks, only then the sensor.");
    static string Rear => Say.It("Check the connector and the cable of the rear sensor, only then the sensor.");
    static string Tank => Say.It("Check the fuel cap and the hoses of the tank ventilation. The car can be driven with it.");
    static string Throttle => Say.It("Check the connector of the throttle and whether the throttle is dirty.");

    /// <summary>Codes as SAE J2012 numbers them; null for one that is not here.</summary>
    public static string? ForCode(string code) => code switch
    {
        "P0300" => Ignition,
        "P0301" or "P0302" or "P0303" or "P0304" => Say.With($"Cylinder {code[^1]} misfires. {Ignition}"),
        "P0420" or "P0421" => Catalyst,
        "P0171" => Say.With($"The mixture is lean. {Lean}"),
        "P0172" => Say.With($"The mixture is rich. {Rich}"),
        "P0105" or "P0106" or "P0107" or "P0108" => Say.It("Check the connector and the hose of the intake pressure sensor and look for false air."),
        "P0110" or "P0111" or "P0112" or "P0113" => Say.It("Check the connector of the intake air temperature sensor."),
        "P0115" or "P0116" or "P0117" or "P0118" => Say.It("Check the connector of the engine temperature sensor and the coolant level. Until it is repaired, watch that the engine does not overheat."),
        "P0125" or "P0128" => Say.It("The engine warms up slowly. Check the thermostat and the coolant level."),
        "P0120" or "P0121" or "P0122" or "P0123" or "P0220" or "P0221" or "P0222" or "P0223" or "P2135" => Throttle,
        "P0130" or "P0131" or "P0132" or "P0133" or "P0134" or "P0135" => Front,
        "P0136" or "P0137" or "P0138" or "P0139" or "P0140" or "P0141" => Rear,
        "P0201" or "P0202" or "P0203" or "P0204" => Say.With($"Check the connector and the cable of the injector of cylinder {code[^1]}."),
        "P0325" or "P0326" or "P0327" or "P0328" => Say.It("Check the connector and the tightening of the knock sensor."),
        "P0335" or "P0336" => Say.It("Check the connector of the engine speed sensor and whether it is clean. Because of it the engine can die or not start."),
        "P0340" or "P0341" => Say.It("Check the connector of the camshaft sensor and the valve timing."),
        "P0350" or "P0351" or "P0352" or "P0353" or "P0354" => Say.It("Check the coil, its connector and the spark plug leads."),
        "P0440" or "P0441" or "P0442" or "P0443" or "P0444" or "P0445" or "P0455" or "P0456" => Tank,
        "P0480" or "P0481" => Say.It("Check the radiator fan, its fuse and relay. Watch the engine temperature in a jam."),
        "P0500" or "P0501" => Say.It("Check the speed sensor and its cable."),
        "P0505" or "P0506" or "P0507" => Say.It("Check for a dirty throttle and false air in the intake."),
        "P0560" or "P0562" or "P0563" => Say.It("Measure the battery and the charging, check the terminals and the ground."),
        _ => null,
    };

    /// <param name="monitor">Number of the self-test as SAE J1979 has it.</param>
    public static string? ForTest(string monitor) => monitor switch
    {
        "21" => Catalyst,
        "01" or "41" => Front,
        "02" or "42" => Rear,
        "39" or "3A" or "3B" or "3C" or "3D" => Tank,
        "81" => $"{Lean} {Rich}",
        "A1" or "A2" or "A3" or "A4" or "A5" => Ignition,
        _ => null,
    };

    public static string After(string said, string? advice) => advice is null ? said : $"{said} {advice}";
}
