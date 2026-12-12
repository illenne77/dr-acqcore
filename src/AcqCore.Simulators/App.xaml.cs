using System.Windows;

namespace AcqCore.Simulators;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // "--write-worklist <폴더>": 창을 띄우지 않고 Orthanc용 워크리스트 파일(.wl)만 쓰고 끝낸다.
        int index = Array.IndexOf(e.Args, "--write-worklist");
        if (index >= 0)
        {
            int exitCode = 0;
            try
            {
                if (index + 1 >= e.Args.Length)
                {
                    throw new ArgumentException("폴더를 주지 않았습니다.");
                }
                SampleData.WriteWorklistFiles(e.Args[index + 1]);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show($"워크리스트 파일을 쓰지 못했습니다: {error.Message}", "AcqCore 시뮬레이터");
                exitCode = 1;
            }
            Shutdown(exitCode);
            return;
        }
        new MainWindow().Show();
    }
}
