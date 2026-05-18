# Identium Reader Demo (C# / WPF)

A minimal **C# reference application** that demonstrates the four core
operations of the Identium UHF RFID reader SDK (`ModuleAPI.dll`):

1. **Connect / disconnect** — `Reader.Create()` / `Reader.Destroy()`
2. **Select antennas + per-port power** — `AntPowerConf` ParamSet
3. **Single-tag read** — `Reader.Read(timeout)`
   **Continuous inventory** — `Reader.StartReading()` / `StopReading()` with the `TagsRead` event
4. **Enable / disable individual antenna ports** — via `SimpleReadPlan(activeAnts)`

The UI uses the same dark theme palette as the main **Identium ReaderSense** app
(violet/sky/emerald accents on a deep navy background), so customers and
integrators see a consistent look across the two tools.

---

## Project structure

```
IdentiumReaderDemo/
├── IdentiumReaderDemo.sln       ← Visual Studio solution
├── IdentiumReaderDemo.csproj    ← SDK-style project file (net48 + WPF)
├── App.xaml / App.xaml.cs       ← WPF entry + theme resources
├── MainWindow.xaml              ← UI layout (Connection / Antennas / Inventory)
├── MainWindow.xaml.cs           ← Reader integration (this is what to read)
├── app.manifest                 ← Per-monitor DPI awareness
├── README.md                    ← this file
└── ModuleAPI.dll                ← Vendor SDK — copy here before building
```

---

## Build instructions

### One-time setup

The demo targets **.NET Framework 4.8** (matching the vendor `ModuleAPI.dll`).
You need either:

- **Visual Studio 2019 / 2022** with the *.NET desktop development* workload installed, **or**
- **.NET SDK 6+** and the .NET Framework 4.8 targeting pack (Build Tools "Individual components → .NET Framework 4.8 SDK and targeting pack").

Then drop `ModuleAPI.dll` (the vendor SDK assembly) into this folder. The DLL
ships with every Identium UHF reader SDK distribution. If you don't have a
copy, you can extract it from the **Identium ReaderSense** Windows installer
(`Identium ReaderSense Setup 2.0.x.exe` → unpack with 7-zip → look inside
`$PLUGINSDIR/app-64.7z/resources/bridge/ModuleAPI.dll`), or contact your
Identium support representative.

### Build & run

**Via Visual Studio:**
1. Open `IdentiumReaderDemo.sln`
2. Build → Build Solution (Ctrl+Shift+B)
3. Run with F5

**Via CLI:**
```
dotnet build IdentiumReaderDemo.csproj -c Release
.\bin\Release\net48\IdentiumReaderDemo.exe
```

The resulting `IdentiumReaderDemo.exe` is fully self-contained except for
`ModuleAPI.dll` (which gets copied to the output folder by MSBuild because
`<Private>true</Private>` is set on the reference). To distribute, ship the
exe plus the DLL together.

### Running on macOS / Linux

The exe also runs unmodified under **Mono** (`mono IdentiumReaderDemo.exe`).
The network-TCP code path works fine, but the USB-HID / COM paths inside
`ModuleAPI.dll` reach for Windows-native libraries — for those you need a
real Windows host.

---

## Usage

1. Plug in / power up an Identium reader.
2. Launch the demo and enter its address in the **Reader Address** box:
   - Plain IP: `192.168.1.100`
   - TCP URI: `tcp://192.168.1.100`
   - USB: `usb`
   - COM port: `COM3:`
3. Pick the region and the number of antenna ports the reader physically has (1, 4 or 8).
4. Click **Connect**. The right-hand panel populates with a row per antenna.
   - Antennas the reader actually detects on the connector get a green `DETECTED` badge.
   - Edit each row's *Read Power* (in 1/100 dBm — 2500 = 25 dBm) and click **Apply Antenna Config**.
5. Click **Single Read** for a one-shot blocking read, or **Start** for
   continuous inventory. Tags stream into the table at the bottom with
   antenna, RSSI, total read count, and last-seen timestamp.

---

## How it talks to the SDK

Every interesting call is in [`MainWindow.xaml.cs`](MainWindow.xaml.cs).
Highlights:

| Operation | SDK call |
|---|---|
| Connect | `Reader.Create(uri, region, antCount)` |
| Disconnect | `_reader.Disconnect()` |
| Detect connected antennas | `_reader.ParamSet("CheckAntConnection", true)` then `_reader.ParamGet("ConnectedAntennas")` |
| Read versions | `_reader.ParamGet("SoftwareVersion" / "HardwareVersion" / "RfPowerMax" / "RfPowerMin")` |
| Per-port power | `_reader.ParamSet("AntPowerConf", new AntPower[]{ ... })` |
| Single read | `TagReadData[] reads = _reader.Read(timeoutMs)` |
| Start inventory | Set `ReadPlan` (which antennas) + `BackReadOption` (metadata flags), subscribe to `TagsRead`, call `StartReading()` |
| Stop inventory | `_reader.StopReading()` + unsubscribe |

The `TagsRead` event fires on a background SDK thread, so the handler
marshals to the WPF UI thread via `Dispatcher.BeginInvoke` before touching
the `ObservableCollection<TagRow>` the DataGrid is bound to.

---

## Related

If you want the full-featured production application (configuration,
AI-driven settings optimisation, factory QC suite, firmware update, auto
mode and more), see **Identium ReaderSense**:

- Public release page: https://github.com/Identiumtech/IdentiumReaderSense/releases/latest
- Direct download (Windows): [Identium.ReaderSense.Setup.2.0.0.exe](https://github.com/Identiumtech/IdentiumReaderSense/releases/download/v2.0.0/Identium.ReaderSense.Setup.2.0.0.exe)
- Direct download (macOS Apple Silicon): [Identium.ReaderSense-2.0.0-arm64.dmg](https://github.com/Identiumtech/IdentiumReaderSense/releases/download/v2.0.0/Identium.ReaderSense-2.0.0-arm64.dmg)
- Direct download (macOS Intel): [Identium.ReaderSense-2.0.0.dmg](https://github.com/Identiumtech/IdentiumReaderSense/releases/download/v2.0.0/Identium.ReaderSense-2.0.0.dmg)

---

## License

Reference implementation provided by Identium Tech Solutions for customer
integration. Use freely as a starting point for your own integrations against
Identium UHF RFID readers; the vendor `ModuleAPI.dll` is licensed separately
under the SDK terms supplied with your reader.

© Identium Tech Solutions Pvt Ltd
