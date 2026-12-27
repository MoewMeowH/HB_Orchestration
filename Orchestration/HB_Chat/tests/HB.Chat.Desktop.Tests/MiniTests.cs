using System.Drawing;
using HB.Chat.Desktop;

namespace HB.Chat.Desktop.Tests;

/// <summary>2-3 c: 미니 창이 보일 방 · 단축키 읽기 · 미니 창 위치.</summary>
public sealed class MiniTests
{
    private static RoomState R(string id, string activity) => new(id, "방 " + id, activity, false, 0);

    [Fact]
    public void Message_TakesOnlyKnownShapes()
    {
        Assert.Equal(new MiniMessage(true, null), MiniMessage.Parse("""{"type":"open-main"}"""));
        Assert.Equal(new MiniMessage(false, null), MiniMessage.Parse("""{"type":"pin-room","roomId":null}"""));
        Assert.Equal(new MiniMessage(false, "0123456789ab"), MiniMessage.Parse("""{"type":"pin-room","roomId":"0123456789ab"}"""));
        foreach (var bad in new[] { null, "", "x", "null", "3", "[]", "\"open-main\"", "{}", """{"type":3}""", """{"type":"other"}""", """{"type":"pin-room"}""",
                     """{"type":"pin-room","roomId":3}""", """{"type":"pin-room","roomId":""}""", """{"type":"pin-room","roomId":"../Settings"}""", """{"type":"\ud800"}""" })
            Assert.Null(MiniMessage.Parse(bad));
    }

    [Fact]
    public void Pick_PinnedThenApprovalThenMostRecent()
    {
        RoomState[] rooms = [R("recent", "Idle"), R("busy", "Busy"), R("ask", "Approval")]; // /api/rooms는 최근 활동 순
        Assert.Equal("ask", MiniRoom.Pick(rooms, null));
        Assert.Equal("busy", MiniRoom.Pick(rooms, "busy"));
        Assert.Equal("ask", MiniRoom.Pick(rooms, "gone"));                     // 고정한 방이 없어짐
        Assert.Equal("recent", MiniRoom.Pick([R("recent", "Idle"), R("busy", "Busy")], null));
        Assert.Null(MiniRoom.Pick([], null));
    }

    [Fact]
    public void Next_SwitchesOnlyWhenItShould()
    {
        RoomState[] busyBoth = [R("b", "Busy"), R("a", "Busy")];
        Assert.Null(MiniRoom.Next(busyBoth, null, "a"));                                  // 지금 방이 도는 중 — 오가지 않음 (R1)
        Assert.Equal("b", MiniRoom.Next([R("b", "Busy"), R("a", "Idle")], null, "a"));    // 지금 방은 쉬고 다른 방이 돎
        Assert.Null(MiniRoom.Next([R("b", "Idle"), R("a", "Idle")], null, "a"));          // 둘 다 쉼 — 그대로
        Assert.Equal("c", MiniRoom.Next([R("a", "Busy"), R("c", "Approval")], null, "a")); // 승인 기다림이 먼저
        Assert.Null(MiniRoom.Next([R("c", "Approval"), R("d", "Approval")], null, "d"));  // 이미 승인 방을 보는 중
        Assert.Equal("x", MiniRoom.Next([R("x", "Idle")], null, "gone"));                 // 지금 방이 없어짐
        Assert.Equal("x", MiniRoom.Next([R("x", "Idle")], null, null));                   // 처음
        Assert.Equal("p", MiniRoom.Next([R("c", "Approval"), R("p", "Idle")], "p", "c")); // 고정이 승인보다 먼저
        Assert.Null(MiniRoom.Next([], null, "a"));
    }

    [Fact]
    public void KeepPin_DropsOnlyWhenListLacksIt()
    {
        Assert.Equal("p", MiniRoom.KeepPin([R("p", "Idle")], "p"));
        Assert.Null(MiniRoom.KeepPin([R("x", "Idle")], "p"));
        Assert.Equal("p", MiniRoom.KeepPin([], "p")); // 빈 목록(다시 켜는 중)이면 유지 (bde22e2224 C7)
        Assert.Null(MiniRoom.KeepPin([R("x", "Idle")], null));
    }

    /// <summary>Ctrl+K로 옮긴 방은 창을 떠나도 그대로 — 두고 온 기다리는 방 · 도는 방으로 되돌아가지 않는다.</summary>
    [Fact]
    public void Move_StaysWhenAutomatic()
    {
        RoomState[] rooms = [R("busy", "Busy"), R("ask", "Approval"), R("mine", "Idle")];
        var choice = new MiniChoice();
        Assert.Equal("ask", choice.Next(rooms, null, true));
        choice.Move("mine", rooms);
        Assert.Null(choice.Next(rooms, "mine", true));
        Assert.Null(choice.Next(rooms, "mine", false));
        Assert.Null(choice.Next([], "mine", true)); // 다시 켜는 중
        Assert.Null(choice.Next(rooms, "mine", true));
    }

    [Fact]
    public void Move_GivesWayToNewlyWaitingRoom()
    {
        RoomState[] rooms = [R("ask", "Approval"), R("b", "Idle"), R("mine", "Idle")];
        var choice = new MiniChoice();
        choice.Move("mine", rooms);
        Assert.Equal("b", choice.Next([R("ask", "Approval"), R("b", "Approval"), R("mine", "Idle")], "mine", true)); // 두고 온 ask가 아니라 새 b

        choice.Move("mine", rooms);
        Assert.Null(choice.Next([R("ask", "Busy"), R("mine", "Idle")], "mine", true));       // 답했다
        Assert.Equal("ask", choice.Next([R("ask", "Approval"), R("mine", "Idle")], "mine", true)); // 또 기다린다

        choice.Move("mine", rooms);
        Assert.Null(choice.Next([R("b", "Approval"), R("mine", "Approval")], "mine", true)); // 옮긴 방도 기다리면 머문다
        Assert.Equal("b", choice.Next([R("b", "Approval"), R("mine", "Idle")], "mine", true));
    }

    [Fact]
    public void Move_ReturnsToAutomaticWhenRoomGone()
    {
        var choice = new MiniChoice();
        choice.Move("mine", [R("a", "Idle"), R("mine", "Idle")]);
        Assert.Equal("a", choice.Next([R("a", "Idle")], "mine", true));
        Assert.Equal("b", choice.Next([R("b", "Busy"), R("a", "Idle")], "a", true)); // 원래 규칙
    }

    [Fact]
    public void Move_CarriesPinAndHold()
    {
        RoomState[] rooms = [R("ask", "Approval"), R("pin", "Idle"), R("pet", "Idle"), R("mine", "Idle")];
        var choice = new MiniChoice();
        choice.Pin("pin");
        choice.Move("mine", rooms);
        Assert.Equal("mine", choice.Pinned);
        Assert.Null(choice.Next(rooms, "mine", true));

        choice.Pin("pin");
        choice.Held = "pet";
        choice.Move("mine", rooms);
        Assert.Null(choice.Next(rooms, "mine", true));       // 숨길 때까지 붙잡는다
        choice.Held = null;
        Assert.Equal("pin", choice.Next(rooms, "mine", false)); // 고정은 그대로였다

        choice.Pin(null);
        choice.Move("mine", rooms);
        choice.Pin(null); // 머리줄에서 자동을 고름
        Assert.Equal("ask", choice.Next(rooms, "mine", true));
    }

    /// <summary>방금 만든 방으로 옮기면 목록이 늦게 온다 — 그 사이 없어진 방으로 보지 않는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Move_ToRoomNotListedYet_Stays(bool pinned)
    {
        RoomState[] old = [R("ask", "Approval"), R("pin", "Idle")];
        var choice = new MiniChoice();
        if (pinned) choice.Pin("pin");
        choice.Move("new", old);
        Assert.Null(choice.Next(old, "new", true));
        choice.KeepPin([R("ask", "Approval"), R("pin", "Busy")]); // 만들기 전에 받기 시작한 목록
        Assert.Null(choice.Next(old, "new", true));
        RoomState[] fresh = [R("new", "Idle"), .. old];
        choice.KeepPin(fresh);
        Assert.Null(choice.Next(fresh, "new", true));
        choice.KeepPin(old); // 한 번 보인 뒤 없어지면 지워진 것
        Assert.Equal("ask", choice.Next(old, "new", true));
    }

    [Fact]
    public void Move_ToRoomNeverListed_LetsGo()
    {
        RoomState[] rooms = [R("a", "Idle"), R("pin", "Idle")];
        var choice = new MiniChoice();
        choice.Pin("pin");
        choice.Move("gone", rooms);
        choice.KeepPin(rooms);
        choice.KeepPin(rooms);
        Assert.Null(choice.Pinned);
        Assert.Equal("a", choice.Next(rooms, "gone", true));
    }

    /// <summary>스스로 연 방에 닿기 전의 주소는 무시하고, 닿지 못하고 끝나면 다시 주소를 따라간다.</summary>
    [Fact]
    public void Trip_LetsGoWhenCanceled()
    {
        var trip = new MiniTrip();
        Assert.True(trip.Reached("x")); // 기다리는 것이 없다
        trip.Start("a");
        trip.Started("a", 1);
        trip.Start("b"); // 앞 이동은 겹쳐서 취소된다
        Assert.False(trip.Failed(1));
        trip.Started("b", 2);
        Assert.False(trip.Reached("x"));
        Assert.True(trip.Failed(2));
        Assert.True(trip.Reached("x"));
        trip.Start("a");
        trip.Started("a", 3);
        Assert.True(trip.Reached("a"));
        Assert.False(trip.Failed(3));
    }

    [Fact]
    public void OpeningFromPet_ForgetsEarlierMove()
    {
        RoomState[] rooms = [R("a", "Idle"), R("old", "Idle"), R("pet", "Idle"), R("mine", "Idle")];
        var choice = new MiniChoice();
        choice.Move("old", rooms);
        choice.Held = "pet";
        choice.Move("mine", rooms);
        choice.Held = null; // 숨김 — 다시 자동
        Assert.Null(choice.Next(rooms, "mine", false));
    }

    [Theory]
    [InlineData("Ctrl+Alt+Space", Hotkey.Control | Hotkey.Alt, Keys.Space)]
    [InlineData(" ctrl + shift + h ", Hotkey.Control | Hotkey.Shift, Keys.H)]
    [InlineData("Win+Alt+F9", Hotkey.Win | Hotkey.Alt, Keys.F9)]
    [InlineData("Control+Alt+D1", Hotkey.Control | Hotkey.Alt, Keys.D1)]
    public void Hotkey_Parses(string text, uint mods, Keys key) => Assert.Equal(new Hotkey(mods, key), Hotkey.Parse(text));

    [Theory]
    [InlineData("Space")]            // 수정 키 없음 — 아무 키나 가로채지 않는다
    [InlineData("Ctrl+Alt")]         // 키 없음
    [InlineData("Ctrl+A+B")]         // 키 둘
    [InlineData("Ctrl+1")]           // 숫자만 쓰면 Enum이 값으로 읽는다
    [InlineData("Ctrl+Shift+ShiftKey")]
    [InlineData("Ctrl+Nope")]
    [InlineData("Ctrl+A,B")]         // 쉼표는 플래그를 합친다 (bde22e2224 C8)
    [InlineData("Ctrl+LButton")]     // 마우스 단추
    [InlineData("   ")]
    [InlineData("")]
    [InlineData(null)]
    public void Hotkey_RejectsBad(string? text) => Assert.Null(Hotkey.Parse(text));

    [Fact]
    public void Placement_MiniMinimumIsSmallerThanMain()
    {
        Rectangle[] screens = [new(0, 0, 1920, 1040)];
        var mini = new WindowPlacement(1500, 460, 380, 560, false);
        Assert.Null(mini.FitTo(screens));                                    // 큰 창 최소 크기로는 너무 작음
        Assert.NotNull(mini.FitTo(screens, MiniForm.MinSizeMini));
    }
}
