# OBD logger

Records engine values of a car through an ELM327 Bluetooth adapter into a CSV file, so that several
values can be compared at the same moment, and keeps the car's service book. It knows a Dacia Logan
MCV II (D4F 734, petrol + LPG) and a Lada 2112 (1.5 16V, Euro 3); see Cars for adding another.

- `src/Core` talks to the adapter, records and finds the weather; no Android in it.
- `src/Core/profiles` holds what is known about each car, `src/Core/languages` the translations.
- `src/App` is the Android application around it (Android 9 and later; car radios run Android 9 whatever number they show, and there the
  application finds and pairs the adapter itself).
- `src/Desktop` is the Windows application: the same pages, larger charts and the files taken over from the phone.
- `tests/FakeCar.cs` is the simulated adapter and car.

Works with the real Dacia, a KONNWEI KW902 adapter and an Android 12 phone (about 6 fast readings a second).

## Cars

A car is put together from layers, each a file in `src/Core/profiles`. A later kind has the last word:

| `kind` | Holds what is common to | Example |
|---|---|---|
| `common` | all cars | the OBD values, tyres, brakes, the inspection |
| `make` | one make | how the unit is talked to |
| `type` | one type | chassis, gearbox, brakes |
| `engine` | one engine with its unit | the maker's own values, belt, plugs |
| `equipment` | a piece of equipment | LPG, air conditioning, AGM battery |
| `car` | one particular car | its layers (`parts`), registration, repairs, remarks |

A layer says only what differs. In `upkeep` an entry with a known `id` changes the fields it names,
`more` adds a sentence to the note and `"skip": true` removes the thing. In a table of values
(`values`) a row with a known `id` replaces the earlier one; `key`, `length` and `reading` (speed and
order) make it a value of the main loop. `protocols` lists the adapter's protocols: 6 is CAN, 3 to 5 the
K-Line of older cars. `sources` says where the numbers come from. Common OBD values and fault codes work
on any car; a maker's own ones need a table. A misspelled field stops the tests.

To add a car, write `car-<name>.json`, reuse the layers that fit and add the missing ones. The project
and the code stay as they are. `ProfileTests` checks every car that is there; the first and the fourth
test name the present ones.

The car is recognized when it answers: the first time by its protocol, then by a print of its unit
(protocol and the list of common values it offers), kept in the phone. The identification number is not
read. A unit that fits no car is recorded as "Other car" with the common values and touches no service
book; choosing the car by hand makes the next such unit count as it. Two cars with the same protocol have
to be chosen by hand at their first meeting.

The Lada has not been read yet. Its unit should be a Bosch MP7.0 with OBD over the K-Line.

### Your own data

What concerns one owner stays out of the repository, in the ignored folder `private`: `private/profiles` holds
full versions of the car files with the registration (`first_registration`), repairs (`entries`), mileage (`mileage`)
and remarks. A file there takes the place of the shared one with the same name when the application is built, so
an `.apk` or `.exe` built with it carries that data and is not for publishing. Without the folder the cars start with an
empty service book. Recordings belong there too, they hold exact places.

## By itself

Switched on ("Record every drive by itself", on by default in a car radio, off in a phone), the application begins to
wait after the device starts, records each drive once the car answers and ends it two minutes after the engine last
ran. After that only a running engine, or a car that went silent in between, begins another file. `CarWatch` does the waiting; a phone leaves
a parked car alone for 45 minutes at a time, because an adapter falls asleep only when nothing talks to it.
Only one device can hold the adapter, so it should be on in one place. Power may vanish at any moment, so the `.json` is complete all the time.

`DriveAlerts` warns while driving, by a card, a notification and a voice where the device has one: overheating or an engine that stays
cold, charging, fuel trims, misfires other than on a closing throttle, an engine that nearly stalls or dies
while rolling, a blinking engine lamp, emergency mode, and fault codes or failed self-tests that were not there before. The
limits lie outside everything the owner's normal drives contain; a test replays them. It reports only what the unit
measures, silence is no proof of health.

The page of adapters (`AdapterPage`) lists what is paired and in reach, pairs one, tries it and keeps it as the first to use. `Mirror` copies
everything to the folder `Dacia` on a flash drive, a running drive every 15 seconds. The device's own memory stays the first place, so a missing
drive costs nothing. The Windows application takes the drives over as soon as it sees such a flash drive.

"Send all drives" packs everything for the computer, "Send only new ones" what came since. The Windows application then puts the
drives side by side (`DriveOverview`).

## Languages

The source, the profiles, the recordings and the settings are English. What the owner reads and hears goes through `Say`:
`Say.It("...")` for a fixed sentence, `Say.With($"...")` for one with values. `src/Core/languages/cs.tsv` holds the Czech
for each English sentence, name and note, one a line; a part after `^` tells apart uses that only Czech
distinguishes. The language of the phone or of Windows decides: Czech and Slovak get Czech, everything else English;
the Windows application is also Czech where its folder in Documents still has the Czech name. A sentence
without a translation is shown in English, and the tests find it. The name of the Android application is in `src/App/Resources`.

Files, keys, signals and settings also have former, Czech names, which older recordings and installed copies still carry.
`src/Core/former-names.tsv` lists them and `Former` puts the present ones in their place while reading, so old and new drives
stand side by side. Only present names are written. A service book, settings or values found under a former name are saved
under the present one at the first reading and the former file stays. The folder in Documents and the
variable naming another one are also accepted under their former names.

## Safety

`src/Core/CommandGuard.cs` is the only way to the adapter. It lets through a fixed list of
reads; clearing codes, controlling parts and writing cannot be sent. It also refuses a request
whose cut-off remainder would be harmful, because an adapter that restarts mid-command runs
what is left: `0104` (engine load) would become `04` (clear codes). That rules out every Renault
value beginning `22F` or `22EF` and those ending in `04` or `08`. The immobilizer and the
identification numbers of the car are never read.

## Values

The tables in `src/Core/profiles` list every value a car should have: request, group, name,
unit, position and scale of the number, and whether it is recorded unless the owner decides
otherwise. The Renault rows (`unit-renault-v42.tsv`) come from the DDT4All definition `V42_2A_56_V05` of the Valeo V42 unit;
that this car has exactly that unit is not confirmed, so the application asks for each value once
("Find out what the car can do") and saves the answers as `car-values.json`, for other cars with their id behind.

The values with a `key` are read densely; all the other safe ones take turns in a tenth
of the time, unless the owner leaves them out. Fault codes are read every half a minute, self-tests and the freeze frame every five minutes and
whenever the codes change; `states_during_drive` holds what changed. Each request is first measured with and without the number of expected frames at its
end, which spares the adapter's waiting, and the faster way is used (`request_time_ms`).

The unit also tells which of its slow tests it has finished in this drive (0141, saved as `tests_in_drive`). As soon as it
finishes the test of the catalyst, its result is read, so the recording shows what the engine was doing at that moment. The
summary of drives compares the two oxygen sensors as well: how much the rear one swings against the front one in steady driving.

The page of the drive tells whether the engine is warm (coolant of at least 80 °C) and guesses the oil from the time driven since,
because the car tells no present oil temperature. The summaries tell which drives were too short to warm it.

Everything the control unit gives is recorded with its raw reply, bytes without a known meaning included, so that a later idea can
be tried on old drives. A phone adds what it feels itself: `shaking` holds the shaking of each second with all fifty samples in the
raw column, `gps_speed`, `gps_altitude` and, where it has the sensor, `phone_air_pressure`.

While the warm engine idles, the drive measures how much lower than outside the pressure in the intake is, for petrol and LPG apart.
The first five drives teach what is normal; three later ones in a row that are clearly worse raise a warning. It notices an engine
that seals worse than before, not which cylinder, and does not replace measuring the compression.

A recording is pushed to the storage every two seconds, so a radio that loses its power with the ignition keeps it.

## Output

Recordings are called `drive-<time>`. `car`, `profile`, `protocol` and
`print` in the `.json` say which car it was.

`<name>.csv` holds one row per value; an absent value is empty and `status` says why. Rows with
the same `request_id` come from one reply. `<name>.json` holds the fuel and
starting temperatures read from the car, fault codes,
freeze frame, stored self-tests before and after, unsupported values and connection losses.
`connecting` holds the steps of connecting with their times, `summary` the summary shown after the
drive. The moment the owner began to type a note is a row named `note`.

`battery` in the `.json` holds the voltage with the ignition off, before, during and after starting and while charging. It is
the adapter's own reading, taken a few times a second, so the real dip can be deeper.

A note typed in the application is a file of its own, `<name>-note-<time>.json`, or
`note-<time>.json` outside a recording. It holds the text, the moment typing began, the exact
place, the weather and the latest values from the car. Sharing a recording sends its notes too.

The Renault misfire counters come from the DDT4All database
(https://github.com/laravelcompany/ecudocs.com); this car answers them and clears them when the
ignition goes off. What a control unit refuses is asked once and left out.

## Use

Nothing is filled in before a recording: the tab Drive has Start and Stop, and the adapter is found
among the paired devices. Charts shows the running or last drive, Values the table of values, Recordings
the saved recordings with their summary and charts.

At every kilometre the side file gets a row under `kilometres`: the time, the car's total mileage, the
distance driven and the exact place, so a fault stored with its mileage can be matched to a day. A car
that does not give its mileage gets the distance counted from the speed.

The exact places of a drive and of a note stay in the phone and in what the owner shares. The position, rounded to about 10 km, goes to open-meteo.com for the weather. A
recording without internet gets its weather the next time the application is opened.

## Windows

`ObdLogger.exe` is one file that needs nothing installed (Windows 10 or 11, 64-bit). At home it opens what the phone or
the car radio recorded: the button in Recordings, or files, archives and whole folders dragged into the window. In
the car it reads the adapter itself from a notebook with Bluetooth, once the adapter is paired in Windows with the
code 1234. It talks only to classic Bluetooth adapters, such as the KW902; low-energy and USB ones it does not know.

Dragging in a chart zooms in, a double click shows the whole again, and any other recorded value can be added as a
chart. Everything is kept in `Documents/Car recordings`, or in the folder named by `OBD_LOGGER_FOLDER`. A service book from the
phone replaces the one here after a question, and the replaced one goes to `Backups`. The application makes no
connection to the internet, so its own recordings have neither the place nor the weather.

The live reading has been tried only with the simulated car, not yet with a real adapter.

## Upkeep

The tab Upkeep keeps what has to be changed, repaired and checked. Each item is due by distance or by
time, whichever comes first; tyres by the forecast for the week and the winter period, the battery by
its voltage while starting, the spark plugs also by misfires. The mileage comes from the car or from the
owner, and between the two it is carried on at the usual pace and marked as an estimate. Parts that
are changed when worn stand apart in one list for the garage: they are announced only once their change is on
record and their usual life is over. A notification
comes once a day at most and repeats an item after a week. A readable copy of the book is `service-book-<date>.json`; a phone and a car
radio keep one each. Each car has its own book and the profiles name where the intervals come from.

A recording begun with Start ends with Stop, or by itself 10 minutes after the engine last ran. `warnings` holds the warnings.

## Test

    dotnet test tests

A Debug build records from the simulated car when started with the intent extra
`--ez simulated true`; with `--ez check true` too it checks the values. The Windows one does so with `--simulate`. One test replays a real
recording when `DACIA_DRIVE` holds the path of its CSV.

## Build

`build.cmd` runs the tests, builds all three files and puts them into `dist`. The Windows one alone:

    dotnet publish src/Desktop -c Release -o dist

By hand: the Android tools live in
`E:/Android` and need no administrator:

    E:/Android/dotnet/dotnet.exe build src/App -c Release -p:AndroidSdkDirectory=E:/Android/sdk -p:JavaSdkDirectory=E:/Android/jdk -p:AndroidKeyStore=True -p:AndroidSigningKeyStore=E:/Android/dacia-obd.keystore -p:AndroidSigningKeyAlias=androiddebugkey -p:AndroidSigningStorePass=android -p:AndroidSigningKeyPass=android

Copy `src/App/bin/Release/net10.0-android/cz.osobni.daciaobd-Signed.apk` to
`dist/ObdLogger.apk`. The same command with `-p:ForRadio=true` makes the larger file for a car
radio, `dist/ObdLogger-radio.apk`. An update installs over the old version only when it is signed with the
same `dacia-obd.keystore`, which is not in the repository; anyone else signs with a key of their own.

## Licence

GPL-3.0, see `LICENSE`: the table of Renault values is derived from the [DDT4All](https://github.com/cedricp/ddt4all)
database, which has that licence. Nobody guarantees anything; use it on your own car at your own risk.
