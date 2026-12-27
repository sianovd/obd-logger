# Dacia OBD logger

Records engine values of a car through an ELM327 Bluetooth adapter into a CSV file, so that several
values can be compared at the same moment, and keeps the car's service book. It knows a Dacia Logan
MCV II (D4F 734, petrol + LPG) and a Lada 2112 (1.5 16V, Euro 3); see Cars for adding another.

- `src/Core` talks to the adapter, records and finds the weather; no Android in it.
- `src/Core/profiles` holds what is known about each car.
- `src/App` is the Android application around it (Android 9 and later; car radios run Android 9 whatever number they show, and there the
  application finds and pairs the adapter itself).
- `tests/FakeCar.cs` is the simulated adapter and car.

Works with the real Dacia, a KONNWEI KW902 adapter and an Android 12 phone (about 6 fast readings a second).

## Cars

A car is put together from layers, each a file in `src/Core/profiles`. A later kind has the last word:

| `druh` | Holds what is common to | Example |
|---|---|---|
| `spolecne` | all cars | the OBD values, tyres, brakes, STK |
| `znacka` | one make | how the unit is talked to |
| `typ` | one type | chassis, gearbox, brakes |
| `motor` | one engine with its unit | the maker's own values, belt, plugs |
| `vybava` | a piece of equipment | LPG, air conditioning, AGM battery |
| `auto` | one particular car | its layers (`casti`), registration, repairs, remarks |

A layer says only what differs. In `udrzba` an entry with a known `id` changes the fields it names,
`k_tomu` adds a sentence to the note and `"vynechat": true` removes the thing. In a table of values
(`hodnoty`) a row with a known `id` replaces the earlier one; `klic`, `delka` and `cteni` (speed and
order) make it a value of the main loop. `spojeni` lists the adapter's protocols: 6 is CAN, 3 to 5 the
K-Line of older cars. `zdroje` says where the numbers come from. Common OBD values and fault codes work
on any car; a maker's own ones need a table. A misspelled field stops the tests.

To add a car, write `auto-<name>.json`, reuse the layers that fit and add the missing ones. The project
and the code stay as they are. `ProfileTests` checks every car that is there; the first and the fourth
test name the present ones.

The car is recognized when it answers: the first time by its protocol, then by a print of its unit
(protocol and the list of common values it offers), kept in the phone. The identification number is not
read. A unit that fits no car is recorded as "Jiné auto" with the common values and touches no service
book; choosing the car by hand makes the next such unit count as it. Two cars with the same protocol have
to be chosen by hand at their first meeting.

The Lada has not been read yet. Its unit should be a Bosch MP7.0 with OBD over the K-Line.

### Your own data

What concerns one owner stays out of the repository, in the ignored folder `soukrome`: `soukrome/profiles` holds
full versions of the car files with the registration (`prvni_registrace`), repairs (`zapisy`), mileage (`stav_km`)
and remarks. A file there takes the place of the shared one with the same name when the application is built, so
an `.apk` built with it carries that data and is not for publishing. Without the folder the cars start with an
empty service book. Recordings belong there too, they hold exact places.

## Safety

`src/Core/CommandGuard.cs` is the only way to the adapter. It lets through a fixed list of
reads; clearing codes, controlling parts and writing cannot be sent. It also refuses a request
whose cut-off remainder would be harmful, because an adapter that restarts mid-command runs
what is left: `0104` (engine load) would become `04` (clear codes). That rules out every Renault
value beginning `22F` or `22EF` and those ending in `04` or `08`. The immobilizer and the
identification numbers of the car are never read.

## Values

The tables in `src/Core/profiles` list every value a car should have: request, group, Czech name,
unit, position and scale of the number, and whether it is recorded unless the owner decides
otherwise. The Renault rows (`jednotka-renault-v42.tsv`) come from the DDT4All definition `V42_2A_56_V05` of the Valeo V42 unit;
that this car has exactly that unit is not confirmed, so the application asks for each value once
("Zjistit, co auto umí") and saves the answers as `hodnoty-auta.json`, for other cars with their id behind.

The values with a `klic` are read densely; the other chosen ones take turns in a tenth
of the time. Each request is first measured with and without the number of expected frames at its
end, which spares the adapter's waiting, and the faster way is used (`rychlost_dotazu_ms`).

## Output

Recordings are called `jizda-<time>`, up to version 1.6 `dacia-<time>`. `auto`, `profil`, `protokol` and
`otisk` in the `.json` say which car it was.

`<name>.csv` holds one row per value; an absent value is empty and `status` says why. Rows with
the same `request_id` come from one reply. `<name>.json` holds the fuel and
starting temperatures read from the car, fault codes,
freeze frame, stored self-tests before and after, unsupported values and connection losses.
`pripojovani` holds the steps of connecting with their times, `shrnuti` the summary shown after the
drive. The moment the owner began to type a note is a row named `poznamka`.

`baterie` in the `.json` holds the voltage with the ignition off, before, during and after starting and while charging. It is
the adapter's own reading, taken a few times a second, so the real dip can be deeper.

A note typed in the application is a file of its own, `<name>-poznamka-<time>.json`, or
`poznamka-<time>.json` outside a recording. It holds the text, the moment typing began, the exact
place, the weather and the latest values from the car. Sharing a recording sends its notes too.

The Renault misfire counters come from the DDT4All database
(https://github.com/laravelcompany/ecudocs.com); this car answers them and clears them when the
ignition goes off. What a control unit refuses is asked once and left out.

## Use

Nothing is filled in before a recording: the tab Jízda has Start and Stop, and the adapter is found
among the paired devices. Grafy shows the running or last drive, Hodnoty the table of values, Záznamy
the saved recordings with their summary and charts.

At every kilometre the side file gets a row under `kilometry`: the time, the car's total mileage, the
distance driven and the exact place, so a fault stored with its mileage can be matched to a day. A car
that does not give its mileage gets the distance counted from the speed.

The exact places of a drive and of a note stay in the phone and in what the owner shares. The position, rounded to about 10 km, goes to open-meteo.com for the weather. A
recording without internet gets its weather the next time the application is opened.

## Upkeep

The tab Údržba keeps what has to be changed, repaired and checked. Each item is due by distance or by
time, whichever comes first; tyres by the forecast for the week and the winter period, the battery by
its voltage while starting, the spark plugs also by misfires. The mileage comes from the car or from the
owner, and between the two it is carried on at the usual pace and marked as an estimate. Parts that
are changed when worn stand apart in one list for the garage: they are announced only once their change is on
record and their usual life is over. A notification
comes once a day at most and repeats an item after a week. A readable copy of the book is `udrzba-<date>.json`; a phone and a car
radio keep one each. Each car has its own book and the profiles name where the intervals come from.

A recording ends with Stop, or by itself 10 minutes after the engine last ran.

## Test

    dotnet test tests

A Debug build records from the simulated car when started with the intent extra
`--ez simulated true`; with `--ez check true` too it checks the values. One test replays a real
recording when `DACIA_DRIVE` holds the path of its CSV.

## Build

`sestav.cmd` runs the tests, builds both files and puts them into `dist`. By hand: the Android tools live in
`E:/Android` and need no administrator:

    E:/Android/dotnet/dotnet.exe build src/App -c Release -p:AndroidSdkDirectory=E:/Android/sdk -p:JavaSdkDirectory=E:/Android/jdk -p:AndroidKeyStore=True -p:AndroidSigningKeyStore=E:/Android/dacia-obd.keystore -p:AndroidSigningKeyAlias=androiddebugkey -p:AndroidSigningStorePass=android -p:AndroidSigningKeyPass=android

Copy `src/App/bin/Release/net10.0-android/cz.osobni.daciaobd-Signed.apk` to
`dist/DaciaZaznam.apk`. The same command with `-p:ForRadio=true` makes the larger file for a car
radio, `dist/DaciaZaznam-radio.apk`. An update installs over the old version only when it is signed with the
same `dacia-obd.keystore`, which is not in the repository; anyone else signs with a key of their own.

## Licence

GPL-3.0, see `LICENSE`: the table of Renault values is derived from the [DDT4All](https://github.com/cedricp/ddt4all)
database, which has that licence. Nobody guarantees anything; use it on your own car at your own risk.
