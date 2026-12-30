using HB.Orchestration.ChatUi;

namespace HB.Orchestration.Dashboard;

/// <summary>대시보드 화면에만 드는 설정. 기록을 읽는 값은 <see cref="RecordReadOptions"/> (설정 파일에서는 둘 다 "Dashboard" 절).</summary>
public sealed class DashboardOptions
{
    /// <summary>세션 화면의 스티커 (폴더 · 태그 → 파일 · 자동 스티커). 폴더 경로는 appsettings.local.json에 둔다.</summary>
    public StickerOptions Stickers { get; set; } = new();
}
