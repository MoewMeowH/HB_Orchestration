namespace HB.Orchestration.Agents;

/// <summary>사용 중 설정을 읽어서 고쳐 쓰는 동안의 잠금 (이 PC의 대시보드들 · --config-follow). 읽기부터 교체까지 한 번에 하나만 한다.</summary>
public static class ConfigSaveLock
{
    private const string Name = "HB.Orchestration.Dashboard.ConfigSave";

    /// <param name="busy">10초를 기다려도 다른 저장이 끝나지 않았을 때의 결과.</param>
    public static T Run<T>(Func<T> save, Func<T> busy)
    {
        using var mutex = new Mutex(false, Name);
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { acquired = true; } // 이전 소유자가 종료됐어도 다시 읽고 버전을 검사한다.
            return acquired ? save() : busy();
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
    }
}
