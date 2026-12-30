namespace DanyaVPN.UI;

public sealed record UiState(
    bool IsPersonal,
    bool Dark,
    string State,
    string Message,
    string Server,
    string ServerFlag,
    string ServerLabel,
    UiCurrentServer? Current,
    bool PingingAll,
    UiAutoState Auto,
    string Uptime,
    string Rx,
    string Tx,
    bool Test,
    int TestPort,
    UiHealth Health,
    UiCheck Check,
    List<UiGroup> Groups,
    UiUpdates Updates,
    UiGeo Geo,
    string Mode,
    List<UiModeOption> Modes,
    bool BlockIpv6,
    bool KillSwitch,
    bool Autostart,
    string Theme,
    string Version,
    string Xray);

public sealed record UiCurrentServer(string Flag, string Name, string Desc);

public sealed record UiAutoState(bool Available, bool Selected, bool Connected, List<UiAutoCandidate> Top);

public sealed record UiAutoCandidate(string Link, string Flag, string Name, long? Ms);

public sealed record UiHealth(string Title, string State, string Detail, string At);

public sealed record UiCheck(long Ms, double Down, double Up, bool Speeding, string Line, string Kind, string SpeedLine, string SpeedAt, string At, int Phase=0, int PingDone=0, int PingTotal=0);

public sealed record UiGroup(
    string Id,
    string Title,
    string Subline,
    bool IsSub,
    bool Collapsed,
    string Updated,
    string? Selected,
    string? PingInfo,
    string? PingMore,
    bool Pinging,
    List<UiServer> All);

public sealed record UiServer(
    string Link,
    string Flag,
    string Name,
    string FullName,
    string Desc,
    long? Ms,
    long? Age,
    bool Sel,
    bool Connected);

public sealed record UiUpdates(bool Auto, bool Busy, bool Available, string Text, string Version);

public sealed record UiGeo(string ActiveSource, string Updated);

public sealed record UiModeOption(string Key, string Title);

public sealed record UiTick(string Uptime, string Rx, string Tx);
