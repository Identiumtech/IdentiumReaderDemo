using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ModuleTech;

namespace IdentiumReaderDemo
{
    /// <summary>
    /// Identium Reader Demo — minimal WPF reference application for the
    /// Identium UHF RFID reader SDK.
    ///
    /// Demonstrates the four core SDK operations:
    ///
    ///   1. Connect / disconnect              — Reader.Create / Reader.Destroy
    ///   2. Select antenna count + per-port   — Reader.ParamSet("AntPowerConf", AntPower[])
    ///      power
    ///   3. Single tag read                   — Reader.Read(timeout)
    ///      Continuous inventory start/stop   — Reader.StartReading / StopReading + TagsRead event
    ///   4. Enable / disable antenna ports    — SimpleReadPlan(activeAnts[])
    ///
    /// Everything is in this single file so a developer can read the reader
    /// integration top-to-bottom without chasing imports or DI containers.
    /// </summary>
    public partial class MainWindow : Window
    {
        // ── Reader state ────────────────────────────────────────────────────
        private Reader _reader;                 // null when disconnected
        private bool   _isReading;              // true between StartReading and StopReading
        private int    _antCount = 4;
        private int    _maxPower = 3000;        // 1/100 dBm — reader-reported
        private int    _minPower = 500;

        // ── Tag inventory state (bound to the DataGrid) ─────────────────────
        private readonly ObservableCollection<TagRow> _tags  = new ObservableCollection<TagRow>();
        private readonly Dictionary<string, TagRow>   _index = new Dictionary<string, TagRow>();

        // ── Antenna config (bound to the antennas ItemsControl) ─────────────
        private readonly ObservableCollection<AntennaRow> _antennas = new ObservableCollection<AntennaRow>();

        public MainWindow()
        {
            InitializeComponent();
            TagGrid.ItemsSource      = _tags;
            AntennaPanel.ItemsSource = _antennas;
            RebuildAntennaRows(_antCount);
            UpdateConnectionUI(connected: false);
        }

        // ════════════════════════════════════════════════════════════════════
        // 1. CONNECT / DISCONNECT
        // ════════════════════════════════════════════════════════════════════

        private void Connect_Click(object sender, RoutedEventArgs e)
        {
            if (_reader != null) return;

            string addr   = (IpBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(addr)) { Log("Enter a reader address first."); return; }

            // Accept plain IP / hostname; prepend tcp:// if no scheme provided.
            if (!addr.Contains("://") && !addr.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                                       && !addr.Equals("usb", StringComparison.OrdinalIgnoreCase))
            {
                addr = "tcp://" + addr;
            }

            Region region   = ParseRegion(SelectedText(RegionBox));
            int    antCount = int.Parse(SelectedText(AntCountBox));

            try
            {
                _reader = Reader.Create(addr, region, antCount);

                // Ask the reader to enumerate which physical ports actually have
                // an antenna attached (sets ConnectedAntennas).
                try { _reader.ParamSet("CheckAntConnection", true); } catch { /* not all firmwares */ }

                string sw    = TryGet<string>("SoftwareVersion", "?");
                string hw    = TryGet<string>("HardwareVersion", "?");
                _maxPower    = TryGetInt("RfPowerMax", 3000);
                _minPower    = TryGetInt("RfPowerMin", 500);
                int[] conn   = TryGet<int[]>("ConnectedAntennas", new int[0]) ?? new int[0];

                _antCount = antCount;
                RebuildAntennaRows(antCount, connectedSet: new HashSet<int>(conn));

                VerSwText.Text     = sw;
                VerHwText.Text     = hw;
                PowerRangeText.Text = $"{_minPower / 100.0:F1} – {_maxPower / 100.0:F1} dBm";

                UpdateConnectionUI(connected: true);
                Log($"Connected to {addr} · FW {sw} · HW {hw} · ports detected [{string.Join(",", conn)}]");
            }
            catch (Exception ex)
            {
                _reader = null;
                UpdateConnectionUI(connected: false);
                Log("Connect failed: " + Flatten(ex));
                MessageBox.Show("Could not connect:\n\n" + Flatten(ex),
                    "Identium Reader Demo", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Disconnect_Click(object sender, RoutedEventArgs e)
        {
            if (_reader == null) return;
            try
            {
                if (_isReading)
                {
                    try { _reader.StopReading(); } catch { }
                    try { _reader.TagsRead -= OnTagsRead; } catch { }
                    _isReading = false;
                }
                try { _reader.Disconnect(); } catch { }
            }
            finally
            {
                _reader = null;
                UpdateConnectionUI(connected: false);
                Log("Disconnected.");
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // 2. ANTENNA POWER
        // ════════════════════════════════════════════════════════════════════

        private void ApplyPower_Click(object sender, RoutedEventArgs e)
        {
            if (_reader == null) return;
            try
            {
                // Build AntPower[] for every port — disabled ports get 0 power so
                // the reader keeps them quiet even if accidentally selected by
                // the read plan.
                var arr = _antennas.Select(a => new AntPower(
                    (byte)a.Id,
                    (ushort)(a.Enabled ? Clamp(a.ReadPower,  _minPower, _maxPower) : 0),
                    (ushort)(a.Enabled ? Clamp(a.ReadPower,  _minPower, _maxPower) : 0)
                )).ToArray();
                _reader.ParamSet("AntPowerConf", arr);

                Log("Antenna power applied: " + string.Join(", ",
                    _antennas.Select(a => a.Enabled
                        ? $"Ant{a.Id}={a.ReadPower / 100.0:F1}dBm"
                        : $"Ant{a.Id}=off")));
            }
            catch (Exception ex)
            {
                Log("Apply power failed: " + Flatten(ex));
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // 3. INVENTORY — Start / Stop continuous + Single read
        // ════════════════════════════════════════════════════════════════════

        private void StartRead_Click(object sender, RoutedEventArgs e)
        {
            if (_reader == null || _isReading) return;

            int[] activeAnts = _antennas.Where(a => a.Enabled).Select(a => a.Id).ToArray();
            if (activeAnts.Length == 0)
            {
                Log("Enable at least one antenna before starting an inventory.");
                return;
            }

            try
            {
                // Build the BackReadOption that controls how the reader streams tags
                // back to us during continuous reading.
                var bro = new BackReadOption
                {
                    ReadDuration = 500,           // ms per read cycle
                    ReadInterval = 0,             // no gap between cycles
                    IsFastRead   = false,
                    FRTMetadata  = new BackReadOption.FastReadTagMetaData
                    {
                        IsAntennaID = true,
                        IsRSSI      = true,
                        IsFrequency = true,
                        IsTimestamp = true,
                        IsReadCnt   = true,
                    },
                };

                // ReadPlan tells the reader which physical antenna ports to
                // include in the inventory cycle.
                var plan = new SimpleReadPlan(activeAnts);

                _reader.ParamSet("ReadPlan",       plan);
                _reader.ParamSet("BackReadOption", bro);

                _reader.TagsRead += OnTagsRead;
                _reader.StartReading();
                _isReading = true;

                UpdateReadingUI(reading: true);
                Log($"Inventory started · antennas=[{string.Join(",", activeAnts)}]");
            }
            catch (Exception ex)
            {
                try { _reader.TagsRead -= OnTagsRead; } catch { }
                _isReading = false;
                UpdateReadingUI(reading: false);
                Log("Start failed: " + Flatten(ex));
            }
        }

        private void StopRead_Click(object sender, RoutedEventArgs e)
        {
            if (_reader == null || !_isReading) return;
            try
            {
                _reader.StopReading();
                _reader.TagsRead -= OnTagsRead;
            }
            catch (Exception ex)
            {
                Log("Stop failed: " + Flatten(ex));
            }
            finally
            {
                _isReading = false;
                UpdateReadingUI(reading: false);
                Log($"Inventory stopped · {_tags.Count} unique tag(s) total");
            }
        }

        private void SingleRead_Click(object sender, RoutedEventArgs e)
        {
            if (_reader == null || _isReading) return;
            int[] activeAnts = _antennas.Where(a => a.Enabled).Select(a => a.Id).ToArray();
            if (activeAnts.Length == 0) { Log("Enable at least one antenna first."); return; }
            try
            {
                _reader.ParamSet("ReadPlan", new SimpleReadPlan(activeAnts));
                TagReadData[] reads = _reader.Read(500); // 500 ms blocking read
                if (reads == null || reads.Length == 0)
                {
                    Log("Single read: no tags in field.");
                }
                else
                {
                    foreach (var t in reads) AddOrUpdateTag(t);
                    Log($"Single read: {reads.Length} tag event(s) · {_tags.Count} unique");
                }
            }
            catch (Exception ex)
            {
                Log("Single read failed: " + Flatten(ex));
            }
        }

        private void ClearTags_Click(object sender, RoutedEventArgs e)
        {
            _tags.Clear();
            _index.Clear();
            TagCountText.Text = "0 unique";
            Log("Tag table cleared.");
        }

        // ────────────────────────────────────────────────────────────────────
        // Tag event handler — runs on a background SDK thread, marshal to UI.
        // ────────────────────────────────────────────────────────────────────
        private void OnTagsRead(object sender, TagsReadEventArgs e)
        {
            if (e?.Tags == null || e.Tags.Length == 0) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (var t in e.Tags) AddOrUpdateTag(t);
            }));
        }

        private void AddOrUpdateTag(TagReadData t)
        {
            string epc = t?.EPCString;
            if (string.IsNullOrEmpty(epc)) return;

            int inc = Math.Max(1, t.ReadCount);
            if (_index.TryGetValue(epc, out TagRow row))
            {
                row.Count    += inc;
                row.LastAnt   = t.Antenna;
                row.LastRssi  = t.Rssi;
                row.LastSeen  = DateTime.Now;
            }
            else
            {
                var newRow = new TagRow
                {
                    Epc      = epc,
                    LastAnt  = t.Antenna,
                    LastRssi = t.Rssi,
                    Count    = inc,
                    LastSeen = DateTime.Now,
                };
                _index[epc] = newRow;
                _tags.Add(newRow);
                TagCountText.Text = $"{_tags.Count} unique";
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // UI helpers
        // ════════════════════════════════════════════════════════════════════

        private void RebuildAntennaRows(int count, HashSet<int> connectedSet = null)
        {
            int defaultPower = Math.Min(2500, _maxPower);
            _antennas.Clear();
            for (int i = 1; i <= count; i++)
            {
                bool detected = connectedSet?.Contains(i) ?? false;
                _antennas.Add(new AntennaRow
                {
                    Id          = i,
                    Enabled     = detected || connectedSet == null, // enable known-good ports
                    ReadPower   = defaultPower,
                    IsConnected = detected,
                });
            }
        }

        private void UpdateConnectionUI(bool connected)
        {
            ConnectBtn.IsEnabled    = !connected;
            DisconnectBtn.IsEnabled =  connected;
            IpBox.IsEnabled         = !connected;
            RegionBox.IsEnabled     = !connected;
            AntCountBox.IsEnabled   = !connected;

            ApplyPowerBtn.IsEnabled = connected;
            StartBtn.IsEnabled      = connected && !_isReading;
            StopBtn.IsEnabled       = connected &&  _isReading;
            SingleReadBtn.IsEnabled = connected && !_isReading;

            ConnStatusText.Text     = connected ? "Connected" : "Disconnected";
            ConnStatusEllipse.Fill  = (Brush)FindResource(connected ? "EmeraldBrush" : "MutedSoftBrush");
            ConnStatusText.Foreground = (Brush)FindResource(connected ? "EmeraldBrush" : "MutedBrush");

            if (!connected)
            {
                VerSwText.Text      = "—";
                VerHwText.Text      = "—";
                PowerRangeText.Text = "—";
            }
        }

        private void UpdateReadingUI(bool reading)
        {
            StartBtn.IsEnabled      = (_reader != null) && !reading;
            StopBtn.IsEnabled       = (_reader != null) &&  reading;
            SingleReadBtn.IsEnabled = (_reader != null) && !reading;
            ReadStatusText.Text     = reading ? "Reading…" : "Stopped";
            ReadStatusEllipse.Fill  = (Brush)FindResource(reading ? "EmeraldBrush" : "MutedSoftBrush");
            ReadStatusText.Foreground = (Brush)FindResource(reading ? "EmeraldBrush" : "MutedBrush");
        }

        private void Log(string line)
        {
            LogText.Text = "[" + DateTime.Now.ToString("HH:mm:ss") + "]  " + line;
        }

        // ────────────────────────────────────────────────────────────────────
        // Parameter accessors — swallow exceptions when a key isn't supported
        // by the particular firmware revision; the demo just falls back.
        // ────────────────────────────────────────────────────────────────────
        private T TryGet<T>(string key, T fallback)
        {
            try { object v = _reader.ParamGet(key); return v is T tv ? tv : fallback; }
            catch { return fallback; }
        }
        private int TryGetInt(string key, int fallback)
        {
            try { return Convert.ToInt32(_reader.ParamGet(key)); } catch { return fallback; }
        }

        private static Region ParseRegion(string s)
        {
            switch ((s ?? "").Trim().ToUpperInvariant())
            {
                case "EU":   return Region.EU;
                case "EU2":  return Region.EU2;
                case "PRC":  return Region.PRC;
                case "PRC2": return Region.PRC2;
                case "IN":   return Region.IN;
                case "NA":
                default:     return Region.NA;
            }
        }

        private static int Clamp(int v, int lo, int hi)
            => v < lo ? lo : (v > hi ? hi : v);

        private static string Flatten(Exception ex)
        {
            var msg = ex.Message;
            while ((ex = ex.InnerException) != null) msg += " · " + ex.Message;
            return msg;
        }

        private static string SelectedText(ComboBox cb)
        {
            return (cb.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
        }

        protected override void OnClosed(EventArgs e)
        {
            if (_reader != null)
            {
                try { if (_isReading) _reader.StopReading(); } catch { }
                try { _reader.Disconnect(); } catch { }
                _reader = null;
            }
            base.OnClosed(e);
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // View-model rows — bound to the antenna list + tag DataGrid via WPF
    // data-binding. Implement INotifyPropertyChanged so live updates render
    // without manual refresh calls.
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>One per antenna port; bound to the antenna ItemsControl.</summary>
    public class AntennaRow : INotifyPropertyChanged
    {
        public int    Id      { get; set; }
        public string Label   => $"Ant{Id}";

        private bool _enabled;
        public bool Enabled
        {
            get => _enabled;
            set { if (_enabled != value) { _enabled = value; Notify(nameof(Enabled)); } }
        }

        private int _readPower;
        public int ReadPower
        {
            get => _readPower;
            set
            {
                if (_readPower == value) return;
                _readPower = value;
                Notify(nameof(ReadPower));
                Notify(nameof(ReadPowerDbm));
            }
        }
        public string ReadPowerDbm => $"{_readPower / 100.0:F1} dBm";

        private bool _isConnected;
        public bool IsConnected
        {
            get => _isConnected;
            set { if (_isConnected != value) { _isConnected = value; Notify(nameof(IsConnected));
                                              Notify(nameof(ConnectedLabel));
                                              Notify(nameof(ConnectedBg));
                                              Notify(nameof(ConnectedFg)); } }
        }
        public string ConnectedLabel => _isConnected ? "DETECTED" : "—";
        public Brush  ConnectedBg    => _isConnected
            ? (Brush)Application.Current.FindResource("EmeraldBgBrush")
            : (Brush)Application.Current.FindResource("Surface2Brush");
        public Brush  ConnectedFg    => _isConnected
            ? (Brush)Application.Current.FindResource("EmeraldBrush")
            : (Brush)Application.Current.FindResource("MutedSoftBrush");

        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>One per unique tag EPC; bound to the inventory DataGrid.</summary>
    public class TagRow : INotifyPropertyChanged
    {
        public string Epc { get; set; }

        private int _count;
        public int Count
        {
            get => _count;
            set { if (_count != value) { _count = value; Notify(nameof(Count)); } }
        }

        private int _lastAnt;
        public int LastAnt
        {
            get => _lastAnt;
            set { if (_lastAnt != value) { _lastAnt = value; Notify(nameof(LastAnt)); } }
        }

        private int _lastRssi;
        public int LastRssi
        {
            get => _lastRssi;
            set { if (_lastRssi != value) { _lastRssi = value; Notify(nameof(LastRssi)); } }
        }

        private DateTime _lastSeen;
        public DateTime LastSeen
        {
            get => _lastSeen;
            set { if (_lastSeen != value) { _lastSeen = value; Notify(nameof(LastSeen)); Notify(nameof(LastSeenText)); } }
        }
        public string LastSeenText => _lastSeen.ToString("HH:mm:ss");

        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}
