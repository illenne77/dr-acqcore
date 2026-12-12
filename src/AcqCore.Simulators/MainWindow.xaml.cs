using System.Windows;
using AcqCore.Simulators.Virtual;

namespace AcqCore.Simulators;

/// <summary>가상 장비를 띄우고 상태와 기록을 보여 주는 창. 장비 로직은 SimulatorHost에 있다.</summary>
public partial class MainWindow : Window
{
    private readonly SimulatorHost _host = new();

    public MainWindow()
    {
        InitializeComponent();
        _host.Log += message => Dispatcher.BeginInvoke(() => AddLog(message));
        _host.StateChanged += () => Dispatcher.BeginInvoke(ShowState);
        Loaded += (_, _) => StartHost();
        Closed += async (_, _) => await _host.DisposeAsync();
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
        ShowState();
    }

    private void ShowState()
    {
        (double kilovolts, double mAs) = _host.Technique;
        DetectorText.Text = $"디텍터: {_host.DetectorState}";
        GeneratorText.Text = $"제너레이터: {_host.GeneratorState}   ({kilovolts:0.#} kV, {mAs:0.##} mAs)";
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
}
