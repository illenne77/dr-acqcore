using System.Windows;
using AcqCore.Dicom;
using AcqCore.Simulators.Virtual;

namespace AcqCore.Simulators;

/// <summary>
/// 가상 장비와 가상 PACS를 띄우고 상태와 기록을 보여 주는 창. 장비 로직은 SimulatorHost에, PACS는 LoopbackPacs에 있다.
/// </summary>
public partial class MainWindow : Window
{
    public const int PacsPort = 47104;

    private readonly SimulatorHost _host;
    private LoopbackPacs? _pacs;
    private int _storedCount;

    public MainWindow()
    {
        InitializeComponent();
        AcqCore.Theme.DarkTitleBar.Apply(this);
        _host = new SimulatorHost(new SimulatorOptions { SourceImagePath = SampleData.FindSourceImage() });
        _host.Log += message => Dispatcher.BeginInvoke(() => AddLog(message));
        _host.StateChanged += () => Dispatcher.BeginInvoke(ShowState);
        Loaded += (_, _) => StartHost();
        Closed += async (_, _) =>
        {
            _pacs?.Dispose();
            await _host.DisposeAsync();
        };
    }

    private void StartHost()
    {
        try
        {
            _host.Start();
            PortsText.Text = $"127.0.0.1 — 디텍터 제어 {_host.DetectorControlPort}, 디텍터 영상 {_host.DetectorImagePort}, 제너레이터 {_host.GeneratorPort}";
        }
        catch (System.Net.Sockets.SocketException e)
        {
            PortsText.Text = $"포트를 열지 못했습니다: {e.Message}";
        }
        SourceText.Text = $"영상 바탕: {_host.ImageSource} ({_host.Phantom.Width}×{_host.Phantom.Height})";
        try
        {
            _pacs = new LoopbackPacs(PacsPort, SampleData.Worklist());
            _pacs.Log += message => Dispatcher.BeginInvoke(() => AddLog(message));
            _pacs.Stored += _ => Dispatcher.BeginInvoke(() =>
            {
                _storedCount++;
                ShowPacs();
            });
        }
        catch (Exception e)
        {
            AddLog($"가상 PACS를 띄우지 못했습니다: {e.Message}");
        }
        ShowState();
        ShowPacs();
    }

    private void ShowState()
    {
        (double kilovolts, double mAs) = _host.Technique;
        DetectorText.Text = $"디텍터: {_host.DetectorState}";
        GeneratorText.Text = $"제너레이터: {_host.GeneratorState}   ({kilovolts:0.#} kV, {mAs:0.##} mAs)";
    }

    private void ShowPacs()
    {
        PacsText.Text = _pacs is null
            ? "꺼짐"
            : $"127.0.0.1:{_pacs.Port}, AE 제목 {_pacs.AeTitle} — 워크리스트 {_pacs.Worklist.Count}건, 받은 영상 {_storedCount}장";
    }

    private void AddLog(string message)
    {
        LogList.Items.Add($"{DateTime.Now:HH:mm:ss.fff}  {message}");
        if (LogList.Items.Count > 500)
        {
            LogList.Items.RemoveAt(0);
        }
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private void OnInterlockClick(object sender, RoutedEventArgs e) => _host.InjectInterlockOnNextExposure();

    private void OnDropClick(object sender, RoutedEventArgs e) => _host.InjectImageDropOnNextTransfer();

    private void OnStallClick(object sender, RoutedEventArgs e) => _host.StallResponses(TimeSpan.FromSeconds(10));

    private void OnObjectRemovedChanged(object sender, RoutedEventArgs e) =>
        _host.ObjectPresent = ObjectRemovedBox.IsChecked != true;

    private void OnRejectStoreChanged(object sender, RoutedEventArgs e)
    {
        if (_pacs is not null)
        {
            _pacs.RejectStore = RejectStoreBox.IsChecked == true;
            AddLog(_pacs.RejectStore ? "PACS: 이제부터 저장을 거절함" : "PACS: 저장을 다시 받음");
        }
    }
}
