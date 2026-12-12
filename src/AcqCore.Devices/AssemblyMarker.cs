namespace AcqCore.Devices;

/// <summary>M0 뼈대 단계의 자리 표시. 이 어셈블리를 가리키는 데만 쓴다.</summary>
public static class AssemblyMarker
{
    public static string Name => typeof(AssemblyMarker).Assembly.GetName().Name!;
}
