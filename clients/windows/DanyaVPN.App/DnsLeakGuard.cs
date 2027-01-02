using System.Runtime.InteropServices;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DanyaVPN;

/// <summary>Динамический сеанс WFP: защита DNS/DoT (53/853), блокировка глобального IPv6 и настраиваемый Kill Switch.</summary>
internal sealed class DnsLeakGuard : SafeHandleZeroOrMinusOneIsInvalid
{
    const uint DynamicSession = 1;
    const uint RpcAuthWinnt = 10;
    const uint FwpUint8 = 1, FwpUint16 = 2, FwpUint32 = 3, FwpUint64 = 4, FwpByteBlobType = 12;
    const uint FwpV4AddrMask = 0x100, FwpV6AddrMask = 0x101;
    const uint MatchEqual = 0, MatchFlagsNoneSet = 8, MatchNotEqual = 10, MatchPrefix = 11;
    const uint IsLoopback = 1, ActionBlock = 0x1001, ActionPermit = 0x1002;
    const byte WeightDirect = 15, WeightAppBlock = 14, WeightPermit = 13, WeightBlock = 10;

    static readonly Guid TransportV4 = new("09e61aea-d214-46e2-9b21-b26b0b2f28c8");
    static readonly Guid TransportV6 = new("e1735bde-013f-4655-b351-a49e15762df0");
    static readonly Guid AleAuthConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    static readonly Guid AleAuthConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    static readonly Guid AleAuthRecvAcceptV4 = new("e1cd9fe7-f4b5-4273-96c0-592e487b8650");
    static readonly Guid AleAuthRecvAcceptV6 = new("a3b42c97-9f04-4672-b87e-cee9c483257f");
    static readonly Guid AleAppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971");
    static readonly Guid IpLocalInterface = new("4cd62a49-59c3-4969-b7f3-bda5d32890a4");
    static readonly Guid IpRemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    static readonly Guid InterfaceIndex = new("667fd755-d695-434a-8af5-d3835a1259bc");
    static readonly Guid RemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");
    static readonly Guid Protocol = new("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
    static readonly Guid Flags = new("632ce23b-5167-435c-86d7-e903684aa80c");

    private DnsLeakGuard() : base(true) { }
    internal bool QBitInstalled { get; private set; }
    internal bool QBitAllowed { get; private set; }

    public static DnsLeakGuard Start(int tunIndex) =>
        Start(tunIndex, blockIpv6: true, killSwitch: false, xrayExePath: null);

    public static DnsLeakGuard Start(int tunIndex, bool blockIpv6 = true, bool killSwitch = false, string? xrayExePath = null, bool qBitDirect = true)
    {
        if (tunIndex < 0) throw new ArgumentOutOfRangeException(nameof(tunIndex));
        var session = new Session { Flags = DynamicSession, TransactionTimeout = 3000 };
        Check(FwpmEngineOpen0(null, RpcAuthWinnt, IntPtr.Zero, ref session, out var engine), "открыть сеанс");
        IntPtr appId = IntPtr.Zero;
        IntPtr selfAppId = IntPtr.Zero;
        try
        {
            if (!string.IsNullOrWhiteSpace(xrayExePath))
            {
                if (!File.Exists(xrayExePath))
                    throw new InvalidOperationException("Защита WFP: не найден xray.exe.");
                Check(FwpmGetAppIdFromFileName0(xrayExePath, out appId), "определить путь xray.exe");
            }

            ulong tunLuid = 0;
            if (tunIndex > 0)
            {
                uint luidErr = ConvertInterfaceIndexToLuid((uint)tunIndex, out tunLuid);
                if (luidErr != 0 || tunLuid == 0)
                    throw new InvalidOperationException($"Защита WFP: не удалось определить LUID адаптера VPN (индекс {tunIndex}, код 0x{luidErr:X8}).");
            }

            Check(FwpmTransactionBegin0(engine, 0), "начать транзакцию");
            var sublayerKey = Guid.NewGuid();
            var sublayer = new SubLayer
            {
                Key = sublayerKey,
                Display = new DisplayData { Name = "DanyaVPN · Protection Sublayer" },
                Weight = 0x7FFF,
            };
            Check(FwpmSubLayerAdd0(engine, ref sublayer, IntPtr.Zero), "добавить подслой WFP");

            // 1. Блокировка DNS (53) и DoT (853) вне TUN и loopback
            foreach (var layer in new[] { TransportV4, TransportV6 })
            {
                foreach (uint port in new uint[] { 53, 853 })
                {
                    engine.BlockDnsOrDot(sublayerKey, layer, (uint)tunIndex, 6, port);
                    engine.BlockDnsOrDot(sublayerKey, layer, (uint)tunIndex, 17, port);
                }
            }

            // 2. Блокировка глобального IPv6 (если включена)
            if (blockIpv6)
            {
                engine.AddIpv6Guard(sublayerKey, allowTunLuid: 0, appId, "DanyaVPN · IPv6 block", includeRecv: killSwitch);
            }

            // 3. Kill Switch (если включён)
            if (killSwitch)
            {
                if (tunLuid == 0 && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
                {
                    if (FwpmGetAppIdFromFileName0(Environment.ProcessPath, out selfAppId) != 0)
                        selfAppId = IntPtr.Zero;
                }
                engine.AddKillSwitchV4(sublayerKey, tunLuid, appId, selfAppId);
                if (!blockIpv6)
                {
                    engine.AddIpv6Guard(sublayerKey, allowTunLuid: tunLuid, appId, "DanyaVPN · Kill Switch IPv6", includeRecv: true);
                }
            }

            engine.AddQBitPolicy(sublayerKey, tunIndex, qBitDirect && (!killSwitch || tunLuid != 0));
            Check(FwpmTransactionCommit0(engine), "включить фильтры");
            return engine;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
        finally
        {
            if (selfAppId != IntPtr.Zero) FwpmFreeMemory0(ref selfAppId);
            if (appId != IntPtr.Zero) FwpmFreeMemory0(ref appId);
        }
    }

    internal static IEnumerable<ulong> PhysicalRoutes(int excludedIndex)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
                continue;
            ulong luid;
            try
            {
                var props = nic.GetIPProperties();
                var ip = props.GetIPv4Properties();
                if (ip is null || ip.Index == excludedIndex ||
                    !props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(System.Net.IPAddress.Any))) continue;
                // Wintun and other software adapters can also report Ethernet.
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\" + nic.Id + @"\Connection");
                var bus = (key?.GetValue("PnpInstanceID") as string)?.Split('\\')[0].ToUpperInvariant();
                if (bus is not ("PCI" or "USB") ||
                    ConvertInterfaceIndexToLuid((uint)ip.Index, out luid) != 0 || luid == 0) continue;
            }
            catch (Exception e) when (e is NetworkInformationException or IOException or UnauthorizedAccessException)
            {
                continue;
            }
            yield return luid;
        }
    }

    // ALE_APP_ID is a lower-case UTF-16 device path, including its terminating NUL.
    // WFP compares FWP_MATCH_PREFIX byte blobs from the end. Use this only to deny.
    // A user-writeable path must never acquire a Kill Switch exception by name.
    void DenyClientName(Guid sublayer, string exe)
    {
        var suffix = "\\" + exe;
        var data = Marshal.StringToHGlobalUni(suffix);
        IntPtr blob = IntPtr.Zero;
        try
        {
            blob = Marshal.AllocHGlobal(Marshal.SizeOf<Blob>());
            Marshal.StructureToPtr(new Blob { Size = checked((uint)(suffix.Length + 1) * 2), Data = data }, blob, false);
            var app = new Condition(AleAppId, MatchPrefix, FwpByteBlobType, (UIntPtr)blob.ToInt64());
            foreach (var layer in new[] { AleAuthConnectV4, AleAuthConnectV6, AleAuthRecvAcceptV4, AleAuthRecvAcceptV6 })
                AddFilter(sublayer, layer, "DanyaVPN · " + exe + " deny", ActionBlock, WeightAppBlock, [app]);
        }
        finally
        {
            if (blob != IntPtr.Zero) Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(data);
        }
    }

    void AddQBitPolicy(Guid sublayer, int tunIndex, bool direct)
    {
        DenyClientName(sublayer, "qbittorrent.exe");
        DenyClientName(sublayer, "qbittorrent-nox.exe");
        DenyClientName(sublayer, "qbittorrentportable.exe");
        var roots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Environment.GetFolderPath(folder)).Where(Path.IsPathFullyQualified)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var path = Path.Combine(root, "qBittorrent", "qbittorrent.exe");
            if (!File.Exists(path)) continue;
            QBitInstalled = true;
            bool trustedLocation = (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                (File.GetAttributes(Path.GetDirectoryName(path)!) & FileAttributes.ReparsePoint) == 0;
            Check(FwpmGetAppIdFromFileName0(path, out var id), "определить путь qBittorrent");
            var allocs = new List<IntPtr>();
            try
            {
                var app = new Condition(AleAppId, MatchEqual, FwpByteBlobType, (UIntPtr)(ulong)id.ToInt64());
                // Default deny, even before Wintun exists and when Kill Switch is off.
                foreach (var layer in new[] { AleAuthConnectV4, AleAuthConnectV6, AleAuthRecvAcceptV4, AleAuthRecvAcceptV6 })
                    AddFilter(sublayer, layer, "DanyaVPN · qBittorrent deny", ActionBlock, WeightAppBlock, [app]);
                if (!direct || !trustedLocation) continue;
                foreach (var luid in PhysicalRoutes(tunIndex))
                {
                    var pLuid = (UIntPtr)AllocUInt64(luid, allocs).ToInt64();
                    AddFilter(sublayer, AleAuthConnectV4, "DanyaVPN · qBittorrent direct IPv4",
                        ActionPermit, WeightDirect, [app, new(IpLocalInterface, MatchEqual, FwpUint64, pLuid)]);
                    AddFilter(sublayer, AleAuthRecvAcceptV4, "DanyaVPN · qBittorrent direct IPv4 inbound",
                        ActionPermit, WeightDirect, [app, new(IpLocalInterface, MatchEqual, FwpUint64, pLuid)]);
                    QBitAllowed = true;
                }
            }
            finally
            {
                foreach (var p in allocs) Marshal.FreeHGlobal(p);
                FwpmFreeMemory0(ref id);
            }
        }
    }

    void BlockDnsOrDot(Guid sublayer, Guid layer, uint tunIndex, uint protocol, uint port)
    {
        var list = new List<Condition>
        {
            new(Flags, MatchFlagsNoneSet, FwpUint32, new UIntPtr(IsLoopback)),
            new(RemotePort, MatchEqual, FwpUint16, new UIntPtr(port)),
            new(Protocol, MatchEqual, FwpUint8, new UIntPtr(protocol)),
        };
        if (tunIndex > 0)
            list.Add(new(InterfaceIndex, MatchNotEqual, FwpUint32, new UIntPtr(tunIndex)));
        AddFilter(sublayer, layer, "DanyaVPN · DNS/DoT protection", ActionBlock, WeightBlock, list.ToArray());
    }

    void AddIpv6Guard(Guid sublayer, ulong allowTunLuid, IntPtr appId, string blockName, bool includeRecv = false)
    {
        var allocs = new List<IntPtr>();
        try
        {
            var layers = includeRecv ? new[] { AleAuthConnectV6, AleAuthRecvAcceptV6 } : new[] { AleAuthConnectV6 };
            foreach (var layer in layers)
            {
                AddV6PermitMask(sublayer, layer, allocs, [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1], 128, "DanyaVPN · Allow IPv6 loopback");
                AddV6PermitMask(sublayer, layer, allocs, [0xFE, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 10, "DanyaVPN · Allow IPv6 link-local");
                AddV6PermitMask(sublayer, layer, allocs, [0xFC, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 7, "DanyaVPN · Allow IPv6 ULA");
                if (appId != IntPtr.Zero)
                    AddFilter(sublayer, layer, "DanyaVPN · Allow xray IPv6", ActionPermit, WeightPermit,
                        [new(AleAppId, MatchEqual, FwpByteBlobType, (UIntPtr)(ulong)appId.ToInt64())]);
                if (allowTunLuid != 0)
                {
                    var pLuid = AllocUInt64(allowTunLuid, allocs);
                    AddFilter(sublayer, layer, "DanyaVPN · Allow TUN IPv6", ActionPermit, WeightPermit,
                        [new(IpLocalInterface, MatchEqual, FwpUint64, (UIntPtr)(ulong)pLuid.ToInt64())]);
                }
                AddFilter(sublayer, layer, blockName, ActionBlock, WeightBlock, []);
            }
        }
        finally
        {
            foreach (var p in allocs) Marshal.FreeHGlobal(p);
        }
    }

    void AddKillSwitchV4(Guid sublayer, ulong tunLuid, IntPtr appId, IntPtr selfAppId)
    {
        var allocs = new List<IntPtr>();
        try
        {
            foreach (var layer in new[] { AleAuthConnectV4, AleAuthRecvAcceptV4 })
            {
                AddV4PermitMask(sublayer, layer, allocs, 0x7F000000u, 0xFF000000u, "DanyaVPN · Kill Switch allow loopback");
                AddV4PermitMask(sublayer, layer, allocs, 0x0A000000u, 0xFF000000u, "DanyaVPN · Kill Switch allow LAN 10/8");
                AddV4PermitMask(sublayer, layer, allocs, 0xAC100000u, 0xFFF00000u, "DanyaVPN · Kill Switch allow LAN 172.16/12");
                AddV4PermitMask(sublayer, layer, allocs, 0xC0A80000u, 0xFFFF0000u, "DanyaVPN · Kill Switch allow LAN 192.168/16");
                AddV4PermitMask(sublayer, layer, allocs, 0xA9FE0000u, 0xFFFF0000u, "DanyaVPN · Kill Switch allow link-local");
                AddV4PermitMask(sublayer, layer, allocs, 0xE0000000u, 0xF0000000u, "DanyaVPN · Kill Switch allow multicast");
                AddV4PermitMask(sublayer, layer, allocs, 0xFFFFFFFFu, 0xFFFFFFFFu, "DanyaVPN · Kill Switch allow broadcast");
                if (appId != IntPtr.Zero)
                    AddFilter(sublayer, layer, "DanyaVPN · Kill Switch allow xray", ActionPermit, WeightPermit,
                        [new(AleAppId, MatchEqual, FwpByteBlobType, (UIntPtr)(ulong)appId.ToInt64())]);
                if (tunLuid != 0)
                {
                    var pLuid = AllocUInt64(tunLuid, allocs);
                    AddFilter(sublayer, layer, "DanyaVPN · Kill Switch allow TUN", ActionPermit, WeightPermit,
                        [new(IpLocalInterface, MatchEqual, FwpUint64, (UIntPtr)(ulong)pLuid.ToInt64())]);
                }
                AddFilter(sublayer, layer, "DanyaVPN · Kill Switch IPv4", ActionBlock, WeightBlock, []);
            }

            // Пока TUN не поднят, разрешаем только DanyaVPN.exe TCP/443 к DoH-резолверам для резолва домена сервера.
            if (tunLuid == 0 && selfAppId != IntPtr.Zero)
            {
                var appCond = new Condition(AleAppId, MatchEqual, FwpByteBlobType, (UIntPtr)(ulong)selfAppId.ToInt64());
                var tcpCond = new Condition(Protocol, MatchEqual, FwpUint8, new UIntPtr(6));
                var portCond = new Condition(RemotePort, MatchEqual, FwpUint16, new UIntPtr(443));
                foreach (uint dohIp in new[] { 0x4D580808u, 0x4D580801u, 0x01010101u, 0x08080808u })
                {
                    var pAddr = Marshal.AllocHGlobal(Marshal.SizeOf<V4AddrMask>());
                    allocs.Add(pAddr);
                    Marshal.StructureToPtr(new V4AddrMask { Addr = dohIp, Mask = 0xFFFFFFFFu }, pAddr, false);
                    AddFilter(sublayer, AleAuthConnectV4, "DanyaVPN · Kill Switch pre-TUN DoH", ActionPermit, WeightPermit,
                        [appCond, tcpCond, portCond, new(IpRemoteAddress, MatchEqual, FwpV4AddrMask, (UIntPtr)(ulong)pAddr.ToInt64())]);
                }
            }
        }
        finally
        {
            foreach (var p in allocs) Marshal.FreeHGlobal(p);
        }
    }

    void AddV4PermitMask(Guid sublayer, Guid layer, List<IntPtr> allocs, uint addrHostOrder, uint maskHostOrder, string name)
    {
        var p = Marshal.AllocHGlobal(Marshal.SizeOf<V4AddrMask>());
        allocs.Add(p);
        Marshal.StructureToPtr(new V4AddrMask { Addr = addrHostOrder, Mask = maskHostOrder }, p, false);
        AddFilter(sublayer, layer, name, ActionPermit, WeightPermit,
            [new(IpRemoteAddress, MatchEqual, FwpV4AddrMask, (UIntPtr)(ulong)p.ToInt64())]);
    }

    void AddV6PermitMask(Guid sublayer, Guid layer, List<IntPtr> allocs, byte[] addr16, byte prefixLen, string name)
    {
        var p = Marshal.AllocHGlobal(17);
        allocs.Add(p);
        Marshal.Copy(addr16, 0, p, 16);
        Marshal.WriteByte(p, 16, prefixLen);
        AddFilter(sublayer, layer, name, ActionPermit, WeightPermit,
            [new(IpRemoteAddress, MatchEqual, FwpV6AddrMask, (UIntPtr)(ulong)p.ToInt64())]);
    }

    static IntPtr AllocUInt64(ulong val, List<IntPtr> allocs)
    {
        var p = Marshal.AllocHGlobal(sizeof(ulong));
        allocs.Add(p);
        Marshal.WriteInt64(p, unchecked((long)val));
        return p;
    }

    void AddFilter(Guid sublayer, Guid layer, string name, uint actionType, byte weight, Condition[] conditions)
    {
        GCHandle pin = default;
        try
        {
            IntPtr condPtr = IntPtr.Zero;
            if (conditions.Length > 0)
            {
                pin = GCHandle.Alloc(conditions, GCHandleType.Pinned);
                condPtr = pin.AddrOfPinnedObject();
            }
            var filter = new Filter
            {
                Key = Guid.NewGuid(),
                Display = new DisplayData { Name = name },
                Layer = layer,
                Sublayer = sublayer,
                Weight = new Value(FwpUint8, new UIntPtr(weight)),
                ConditionCount = (uint)conditions.Length,
                Conditions = condPtr,
                Action = new FilterAction { Type = actionType },
            };
            Check(FwpmFilterAdd0(this, ref filter, IntPtr.Zero, out _), $"добавить фильтр ({name})");
        }
        finally
        {
            if (pin.IsAllocated) pin.Free();
        }
    }

    static void Check(uint code, string action)
    {
        if (code != 0) throw new InvalidOperationException($"Защита WFP: не удалось {action} (WFP 0x{code:X8}).");
    }

    protected override bool ReleaseHandle() => FwpmEngineClose0(handle) == 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayData { public string? Name, Description; }
    [StructLayout(LayoutKind.Sequential)]
    struct Session
    {
        public Guid Key;
        public DisplayData Display;
        public uint Flags, TransactionTimeout, ProcessId;
        public IntPtr Sid, UserName;
        public int KernelMode;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct SubLayer
    {
        public Guid Key;
        public DisplayData Display;
        public uint Flags;
        public IntPtr ProviderKey;
        public Blob ProviderData;
        public ushort Weight;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct V4AddrMask { public uint Addr, Mask; }
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Value(uint type, UIntPtr data)
    {
        public readonly uint Type = type;
        public readonly UIntPtr Data = data;
    }
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Condition(Guid field, uint match, uint type, UIntPtr data)
    {
        public readonly Guid Field = field;
        public readonly uint Match = match;
        public readonly Value Value = new(type, data);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public uint Size; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    struct FilterAction { public uint Type; public Guid Key; }
    [StructLayout(LayoutKind.Sequential)]
    struct Filter
    {
        public Guid Key;
        public DisplayData Display;
        public uint Flags;
        public IntPtr Provider;
        public Blob ProviderData;
        public Guid Layer, Sublayer;
        public Value Weight;
        public uint ConditionCount;
        public IntPtr Conditions;
        public FilterAction Action;
        public ulong Context, ContextPadding;
        public IntPtr Reserved;
        public ulong FilterId;
        public Value EffectiveWeight;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    static extern uint ConvertInterfaceIndexToLuid(uint interfaceIndex, out ulong interfaceLuid);
    [DllImport("fwpuclnt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern uint FwpmEngineOpen0(string? server, uint authentication, IntPtr identity, ref Session session, out DnsLeakGuard engine);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern uint FwpmEngineClose0(IntPtr engine);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern uint FwpmTransactionBegin0(DnsLeakGuard engine, uint flags);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern uint FwpmTransactionCommit0(DnsLeakGuard engine);
    [DllImport("fwpuclnt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern uint FwpmSubLayerAdd0(DnsLeakGuard engine, ref SubLayer subLayer, IntPtr securityDescriptor);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern uint FwpmFilterAdd0(DnsLeakGuard engine, ref Filter filter, IntPtr securityDescriptor, out ulong id);
    [DllImport("fwpuclnt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern uint FwpmGetAppIdFromFileName0(string fileName, out IntPtr appId);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern void FwpmFreeMemory0(ref IntPtr p);
}
