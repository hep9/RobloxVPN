using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Vanara.InteropServices;
using Vanara.PInvoke;
using Fwp = Vanara.PInvoke.FwpUClnt;

namespace RobloxVpn.Core;

public sealed class WfpIsolationException : Exception
{
    public WfpIsolationException(string message) : base(message) { }
}

/// <summary>
/// Per-account Windows Filtering Platform isolation.
///
/// The Windows Firewall profiles are NEVER changed by this class. Instead it installs
/// filters in its own high-priority WFP sub-layer that match only the RobloxEnv account
/// (ALE_USER_ID) and DNS traffic (remote port 53):
///
///   * RobloxEnv: permit TCP/UDP only when the outgoing interface is the WireGuard tunnel
///     interface (IP_LOCAL_INTERFACE = tunnel LUID); permit loopback only (needed by
///     Roblox's local IPC); block all other TCP/UDP.
///   * All accounts: DNS (TCP/UDP port 53) is permitted only through the tunnel interface.
///
/// ALL filters (account, loopback, DNS and the ICMP echo rules managed alongside this class)
/// are persistent, so a guard crash cannot remove protection. Teardown/startup recovery must
/// first disable RobloxEnv and confirm that zero processes owned by that account remain, and
/// only then remove the filters. While the guard is down, host DNS/ICMP may be blocked
/// (fail-closed); SCM restarts the guard and recovery restores host networking, or an
/// administrator can run the CLI cleanup command.
/// </summary>
public sealed class WfpIsolation : IDisposable
{
    public static readonly Guid ProviderKey = new("8f041db6-3ad9-4dd3-94a7-7287a0f28cb5");
    public static readonly Guid SubLayerKey = new("11a81555-413c-4a15-a027-0c1c5fc55a04");

    private static readonly Guid UserPermitTcpV4 = new("07c5ce42-01f8-4c7e-a468-40c7b5642b50");
    private static readonly Guid UserPermitUdpV4 = new("30c682df-7b4b-4a9c-9141-5a1ff4bf2d62");
    private static readonly Guid UserPermitTcpV6 = new("b115e5c5-54ae-4bff-9ec6-be27e24c3e8f");
    private static readonly Guid UserPermitUdpV6 = new("be8d727e-ce0e-427f-a042-6c2dcb82ee94");
    private static readonly Guid UserBlockTcpV4 = new("3743d8cd-73ae-4f73-9fd6-f2fc39e7ab51");
    private static readonly Guid UserBlockUdpV4 = new("5800dc77-20b9-4c83-b8d3-2d936310201a");
    private static readonly Guid UserBlockTcpV6 = new("f943afc6-8b11-472c-876e-4e31398bd3ba");
    private static readonly Guid UserBlockUdpV6 = new("b3ebf5ef-a802-42bd-b2ee-0f13ac2d2a08");
    private static readonly Guid LoopbackV4 = new("159bbb70-e611-44f0-8773-1764c8d683f8");
    private static readonly Guid LoopbackV6 = new("d727a8fc-8a46-485e-a259-bcebca3d643a");
    private static readonly Guid DnsPermitTcpV4 = new("a46e1d38-5913-48a5-bff5-c4b26f04b969");
    private static readonly Guid DnsPermitUdpV4 = new("6e26178b-5e61-40aa-8075-3bbbafe03448");
    private static readonly Guid DnsPermitTcpV6 = new("22fb8c72-ab49-4996-bc9b-3b57790d5bbc");
    private static readonly Guid DnsPermitUdpV6 = new("b92ccbcf-81a6-4497-8308-a89c59ce1eab");
    private static readonly Guid DnsBlockTcpV4 = new("50c34828-9aa8-4c98-97fa-355fa9f3e63c");
    private static readonly Guid DnsBlockUdpV4 = new("593e1929-c292-46f4-bc24-d8cd4965f1cb");
    private static readonly Guid DnsBlockTcpV6 = new("61c79910-7be6-4324-8d18-e849d2b60823");
    private static readonly Guid DnsBlockUdpV6 = new("76925bf6-59aa-4ce3-aaef-4afda17fc1e8");

    private static readonly Guid[] AllFilterKeys =
    {
        UserPermitTcpV4, UserPermitUdpV4, UserPermitTcpV6, UserPermitUdpV6,
        UserBlockTcpV4, UserBlockUdpV4, UserBlockTcpV6, UserBlockUdpV6,
        LoopbackV4, LoopbackV6,
        DnsPermitTcpV4, DnsPermitUdpV4, DnsPermitTcpV6, DnsPermitUdpV6,
        DnsBlockTcpV4, DnsBlockUdpV4, DnsBlockTcpV6, DnsBlockUdpV6
    };

    private const int AccountFilterCount = 10; // 8 tunnel/block protocol filters + 2 loopback permits
    private const ulong PermitWeight = 0xF000000000000000UL;
    private const ulong BlockWeight = 0x1000000000000000UL;
    private const ushort SubLayerWeight = 0xFFFF;

    private Fwp.SafeHFWPENG _engine;
    private bool _disposed;

    public WfpIsolation()
    {
        var err = Fwp.FwpmEngineOpen0(null, Rpc.RPC_C_AUTHN.RPC_C_AUTHN_WINNT, IntPtr.Zero, IntPtr.Zero,
            out _engine);
        if (err.Failed)
            throw new WfpIsolationException("Could not open the Windows Filtering Platform engine: " + err);
    }

    /// <summary>Returns the LUID of the named interface, or 0 when it does not exist.</summary>
    public static ulong TryGetInterfaceLuid(string alias)
    {
        try
        {
            if (ConvertInterfaceAliasToLuid(alias, out ulong luid) == 0) return luid;
        }
        catch
        {
            // fall through to zero
        }
        return 0;
    }

    /// <summary>
    /// Applies the per-account isolation for RobloxEnv and the tunnel-scoped DNS policy.
    /// <paramref name="includeDns"/> can be false for diagnostics that must not affect
    /// host DNS at all (used by the low-level fail-closed test).
    /// </summary>
    public void Apply(AppSettings settings, ulong tunnelLuid, bool includeDns = true)
    {
        ThrowIfDisposed();
        if (tunnelLuid == 0)
            throw new WfpIsolationException("The VPN tunnel interface does not exist.");
        if (string.IsNullOrWhiteSpace(settings.EnvironmentSid))
            throw new WfpIsolationException("The environment account SID is not configured.");

        string sid = new SecurityIdentifier(settings.EnvironmentSid).Value;
        IntPtr sidSecurityDescriptor = IntPtr.Zero;
        IntPtr providerGuidPtr = Marshal.AllocHGlobal(16);
        try
        {
            sidSecurityDescriptor = BuildUserSecurityDescriptor(sid);
            Marshal.StructureToPtr(ProviderKey, providerGuidPtr, false);

            var tx = Fwp.FwpmTransactionBegin0(_engine, default);
            if (tx.Failed)
                throw new WfpIsolationException("Could not begin a WFP transaction: " + tx);

            try
            {
                DeleteFiltersAndProviderObjects();
                EnsureProvider(providerGuidPtr);
                EnsureSubLayer(providerGuidPtr);

                foreach (var layer in new[] { Fwp.FWPM_LAYER_ALE_AUTH_CONNECT_V4, Fwp.FWPM_LAYER_ALE_AUTH_CONNECT_V6 })
                {
                    bool v4 = layer == Fwp.FWPM_LAYER_ALE_AUTH_CONNECT_V4;
                    AddProtocolFilters(layer, v4, sidSecurityDescriptor, tunnelLuid, providerGuidPtr);
                    if (includeDns)
                        AddDnsFilters(layer, v4, tunnelLuid, providerGuidPtr);
                }

                var commit = Fwp.FwpmTransactionCommit0(_engine);
                if (commit.Failed)
                    throw new WfpIsolationException("Could not commit the WFP isolation transaction: " + commit);
            }
            catch
            {
                try { Fwp.FwpmTransactionAbort0(_engine); } catch { }
                throw;
            }
        }
        finally
        {
            if (sidSecurityDescriptor != IntPtr.Zero) Marshal.FreeHGlobal(sidSecurityDescriptor);
            Marshal.FreeHGlobal(providerGuidPtr);
        }

        if (!IsApplied(includeDns))
            throw new WfpIsolationException("The WFP isolation filters were not all installed.");
    }

    private void AddProtocolFilters(Guid layer, bool v4, IntPtr sidSd, ulong tunnelLuid, IntPtr providerGuidPtr)
    {
        // Higher weight permit on the tunnel interface; lower weight hard block everywhere else.
        var userSidCondition = Condition.UserSid(sidSd);
        var tunnelCondition = Condition.InterfaceLuid(tunnelLuid);

        AddFilter(
            key: v4 ? UserPermitTcpV4 : UserPermitTcpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
            weight: PermitWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - {settingsName()} permit TCP over tunnel ({layerName(v4)})",
            description: "RobloxEnv may send TCP only through the WireGuard tunnel interface.",
            conditions: new[]
            {
                userSidCondition,
                tunnelCondition,
                Condition.Protocol(ProtocolType.Tcp)
            });

        AddFilter(
            key: v4 ? UserPermitUdpV4 : UserPermitUdpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
            weight: PermitWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - {settingsName()} permit UDP over tunnel ({layerName(v4)})",
            description: "RobloxEnv may send UDP only through the WireGuard tunnel interface.",
            conditions: new[]
            {
                userSidCondition,
                tunnelCondition,
                Condition.Protocol(ProtocolType.Udp)
            });

        AddFilter(
            key: v4 ? UserBlockTcpV4 : UserBlockTcpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK,
            weight: BlockWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - {settingsName()} block TCP outside tunnel ({layerName(v4)})",
            description: "Blocks TCP from RobloxEnv unless it uses the WireGuard tunnel interface.",
            conditions: new[]
            {
                userSidCondition,
                Condition.Protocol(ProtocolType.Tcp)
            });

        AddFilter(
            key: v4 ? UserBlockUdpV4 : UserBlockUdpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK,
            weight: BlockWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - {settingsName()} block UDP outside tunnel ({layerName(v4)})",
            description: "Blocks UDP from RobloxEnv unless it uses the WireGuard tunnel interface.",
            conditions: new[]
            {
                userSidCondition,
                Condition.Protocol(ProtocolType.Udp)
            });

        // Roblox and its support processes use local loopback IPC (and WinINet/WinHTTP may
        // contact local helpers). Loopback stays inside this machine and is not an egress
        // path, so permit it for RobloxEnv while keeping LAN/internet blocked.
        AddFilter(
            key: v4 ? LoopbackV4 : LoopbackV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
            weight: PermitWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - {settingsName()} permit loopback ({layerName(v4)})",
            description: "Allows RobloxEnv to reach local loopback services only (no LAN/internet egress).",
            conditions: new[]
            {
                userSidCondition,
                Condition.LoopbackFlag()
            });
    }

    private void AddDnsFilters(Guid layer, bool v4, ulong tunnelLuid, IntPtr providerGuidPtr)
    {
        // DNS is performed by the Windows DNS Client service, not by the user's process,
        // so a per-user filter cannot see it. DNS is therefore permitted only through the
        // tunnel interface and blocked on every other interface. These filters are persistent
        // (fail-closed across a guard crash); recovery removes them only after the environment
        // account is disabled and all its processes are gone.
        var tunnelCondition = Condition.InterfaceLuid(tunnelLuid);
        var portCondition = Condition.RemotePort(53);

        AddFilter(
            key: v4 ? DnsPermitTcpV4 : DnsPermitTcpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
            weight: PermitWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - DNS TCP via tunnel ({layerName(v4)})",
            description: "DNS over TCP is permitted only through the WireGuard tunnel interface.",
            conditions: new[]
            {
                tunnelCondition,
                portCondition,
                Condition.Protocol(ProtocolType.Tcp)
            });

        AddFilter(
            key: v4 ? DnsPermitUdpV4 : DnsPermitUdpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT,
            weight: PermitWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - DNS UDP via tunnel ({layerName(v4)})",
            description: "DNS over UDP is permitted only through the WireGuard tunnel interface.",
            conditions: new[]
            {
                tunnelCondition,
                portCondition,
                Condition.Protocol(ProtocolType.Udp)
            });

        AddFilter(
            key: v4 ? DnsBlockTcpV4 : DnsBlockTcpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK,
            weight: BlockWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - DNS TCP block off-tunnel ({layerName(v4)})",
            description: "Blocks DNS over TCP on every interface except the WireGuard tunnel.",
            conditions: new[]
            {
                portCondition,
                Condition.Protocol(ProtocolType.Tcp)
            });

        AddFilter(
            key: v4 ? DnsBlockUdpV4 : DnsBlockUdpV6,
            layer: layer,
            action: Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK,
            weight: BlockWeight,
            providerGuidPtr: providerGuidPtr,
            persistent: true,
            name: $"RobloxVPN - DNS UDP block off-tunnel ({layerName(v4)})",
            description: "Blocks DNS over UDP on every interface except the WireGuard tunnel.",
            conditions: new[]
            {
                portCondition,
                Condition.Protocol(ProtocolType.Udp)
            });
    }

    private void AddFilter(
        Guid key,
        Guid layer,
        Fwp.FWP_ACTION_TYPE action,
        ulong weight,
        IntPtr providerGuidPtr,
        bool persistent,
        string name,
        string description,
        Condition[] conditions)
    {
        var allocations = new List<IntPtr>();
        try
        {
            int conditionSize = Marshal.SizeOf<Fwp.FWPM_FILTER_CONDITION0>();
            IntPtr conditionArray = IntPtr.Zero;
            if (conditions.Length > 0)
            {
                conditionArray = Marshal.AllocHGlobal(conditionSize * conditions.Length);
                allocations.Add(conditionArray);
                for (int i = 0; i < conditions.Length; i++)
                {
                    var condition = conditions[i].Build(allocations);
                    Marshal.StructureToPtr(condition, IntPtr.Add(conditionArray, i * conditionSize), false);
                }
            }

            IntPtr weightValuePtr = Marshal.AllocHGlobal(8);
            allocations.Add(weightValuePtr);
            Marshal.WriteInt64(weightValuePtr, unchecked((long)weight));
            var weightValue = new Fwp.FWP_VALUE0 { type = Fwp.FWP_DATA_TYPE.FWP_UINT64 };
            weightValue.uint64 = new SafeCoTaskMemStruct<ulong>(weightValuePtr, false, new SizeT(8));

            var filter = new Fwp.FWPM_FILTER0
            {
                filterKey = key,
                displayData = new Fwp.FWPM_DISPLAY_DATA0 { name = name, description = description },
                flags = persistent ? Fwp.FWPM_FILTER_FLAG.FWPM_FILTER_FLAG_PERSISTENT : Fwp.FWPM_FILTER_FLAG.FWPM_FILTER_FLAG_NONE,
                providerKey = providerGuidPtr,
                layerKey = layer,
                subLayerKey = SubLayerKey,
                weight = weightValue,
                numFilterConditions = (uint)conditions.Length,
                filterCondition = conditionArray,
                action = new Fwp.FWPM_ACTION0 { type = action }
            };

            var err = Fwp.FwpmFilterAdd0(_engine, ref filter, default, out _);
            if (err.Failed)
                throw new WfpIsolationException($"Could not add WFP filter '{name}': {err}");
        }
        finally
        {
            foreach (var p in allocations) Marshal.FreeHGlobal(p);
        }
    }

    private void EnsureProvider(IntPtr providerGuidPtr)
    {
        var key = ProviderKey;
        var get = Fwp.FwpmProviderGetByKey0(_engine, ref key, out var existing);
        using (existing)
        {
            if (get.Succeeded) return;
        }

        var provider = new Fwp.FWPM_PROVIDER0
        {
            providerKey = ProviderKey,
            displayData = new Fwp.FWPM_DISPLAY_DATA0
            {
                name = "RobloxVPN Isolation",
                description = "Per-account isolation for the RobloxVPN environment."
            },
            flags = Fwp.FWPM_PROVIDER_FLAG.FWPM_PROVIDER_FLAG_PERSISTENT
        };
        var err = Fwp.FwpmProviderAdd0(_engine, ref provider, default);
        if (err.Failed)
            throw new WfpIsolationException("Could not create the WFP provider: " + err);
    }

    private void EnsureSubLayer(IntPtr providerGuidPtr)
    {
        var key = SubLayerKey;
        var get = Fwp.FwpmSubLayerGetByKey0(_engine, ref key, out var existing);
        using (existing)
        {
            if (get.Succeeded) return;
        }

        var subLayer = new Fwp.FWPM_SUBLAYER0
        {
            subLayerKey = SubLayerKey,
            displayData = new Fwp.FWPM_DISPLAY_DATA0
            {
                name = "RobloxVPN Isolation",
                description = "Per-account RobloxVPN isolation filters."
            },
            flags = Fwp.FWPM_SUBLAYER_FLAG.FWPM_SUBLAYER_FLAG_PERSISTENT,
            providerKey = providerGuidPtr,
            weight = SubLayerWeight
        };
        var err = Fwp.FwpmSubLayerAdd0(_engine, ref subLayer, default);
        if (err.Failed)
            throw new WfpIsolationException("Could not create the WFP sub-layer: " + err);
    }

    private void DeleteFiltersAndProviderObjects()
    {
        foreach (var original in AllFilterKeys)
        {
            var key = original;
            Fwp.FwpmFilterDeleteByKey0(_engine, ref key);
        }
        var subLayerKey = SubLayerKey;
        Fwp.FwpmSubLayerDeleteByKey0(_engine, ref subLayerKey);
        var providerKey = ProviderKey;
        Fwp.FwpmProviderDeleteByKey0(_engine, ref providerKey);
    }

    /// <summary>True when all expected filters (or all account filters when includeDns=false) exist.</summary>
    public bool IsApplied(bool includeDns = true)
    {
        int count = includeDns ? AllFilterKeys.Length : AccountFilterCount;
        for (int i = 0; i < count; i++)
        {
            var key = AllFilterKeys[i];
            var err = Fwp.FwpmFilterGetByKey0(_engine, ref key, out var filter);
            using (filter)
            {
                if (err.Failed) return false;
            }
        }
        return true;
    }

    public int CountInstalled()
    {
        int count = 0;
        foreach (var original in AllFilterKeys)
        {
            var key = original;
            var err = Fwp.FwpmFilterGetByKey0(_engine, ref key, out var filter);
            using (filter)
            {
                if (err.Succeeded) count++;
            }
        }
        return count;
    }

    /// <summary>Best-effort removal of every filter, the sub-layer and the provider.</summary>
    public void RemoveAll()
    {
        if (_disposed) return;
        DeleteFiltersAndProviderObjects();
    }

    /// <summary>Removes our objects with a fresh engine handle. Useful from cleanup tools.</summary>
    public static void RemoveAllStandalone()
    {
        using var isolation = new WfpIsolation();
        isolation.RemoveAll();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // SafeHFWPENG is a SafeHandle whose release routine closes the WFP engine. Calling
        // FwpmEngineClose0 manually as well double-closes the engine handle (heap corruption).
        try { _engine.Dispose(); } catch { }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WfpIsolation));
    }

    private static string settingsName() => "RobloxEnv";
    private static string layerName(bool v4) => v4 ? "IPv4" : "IPv6";

    private static IntPtr BuildUserSecurityDescriptor(string sid)
    {
        string sddl = "D:(A;;CC;;;" + sid + ")";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out IntPtr sd, out uint size) ||
            sd == IntPtr.Zero)
            throw new WfpIsolationException(
                "Could not build the account security descriptor: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        try
        {
            byte[] bytes = new byte[size];
            Marshal.Copy(sd, bytes, 0, (int)size);
            IntPtr copy = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, copy, bytes.Length);
            return copy;
        }
        finally
        {
            LocalFree(sd);
        }
    }

    private readonly record struct Condition(Guid Field, Fwp.FWP_DATA_TYPE Type, byte UInt8, ushort UInt16, ulong UInt64, IntPtr SecurityDescriptor,
        Fwp.FWP_MATCH_TYPE MatchType = Fwp.FWP_MATCH_TYPE.FWP_MATCH_EQUAL, uint UInt32 = 0)
    {
        public static Condition UserSid(IntPtr securityDescriptor) =>
            new(Fwp.FWPM_CONDITION_ALE_USER_ID, Fwp.FWP_DATA_TYPE.FWP_SECURITY_DESCRIPTOR_TYPE, 0, 0, 0, securityDescriptor);

        public static Condition InterfaceLuid(ulong luid) =>
            new(Fwp.FWPM_CONDITION_IP_LOCAL_INTERFACE, Fwp.FWP_DATA_TYPE.FWP_UINT64, 0, 0, luid, IntPtr.Zero);

        public static Condition Protocol(ProtocolType protocol) =>
            new(Fwp.FWPM_CONDITION_IP_PROTOCOL, Fwp.FWP_DATA_TYPE.FWP_UINT8,
                protocol == ProtocolType.Tcp ? (byte)6 : (byte)17, 0, 0, IntPtr.Zero);

        public static Condition RemotePort(ushort port) =>
            new(Fwp.FWPM_CONDITION_IP_REMOTE_PORT, Fwp.FWP_DATA_TYPE.FWP_UINT16, 0, port, 0, IntPtr.Zero);

        public static Condition LoopbackFlag() =>
            new(Fwp.FWPM_CONDITION_FLAGS, Fwp.FWP_DATA_TYPE.FWP_UINT32, 0, 0, 0, IntPtr.Zero,
                Fwp.FWP_MATCH_TYPE.FWP_MATCH_FLAGS_ALL_SET, 1u); // FWP_CONDITION_FLAG_IS_LOOPBACK

        public Fwp.FWPM_FILTER_CONDITION0 Build(List<IntPtr> allocations)
        {
            var condition = new Fwp.FWPM_FILTER_CONDITION0
            {
                fieldKey = Field,
                matchType = MatchType
            };
            var value = new Fwp.FWP_CONDITION_VALUE0 { type = Type };

            switch (Type)
            {
                case Fwp.FWP_DATA_TYPE.FWP_UINT8:
                    value.uint8 = UInt8;
                    break;
                case Fwp.FWP_DATA_TYPE.FWP_UINT16:
                    value.uint16 = UInt16;
                    break;
                case Fwp.FWP_DATA_TYPE.FWP_UINT32:
                    value.uint32 = UInt32;
                    break;
                case Fwp.FWP_DATA_TYPE.FWP_UINT64:
                {
                    IntPtr ptr = Marshal.AllocHGlobal(8);
                    allocations.Add(ptr);
                    Marshal.WriteInt64(ptr, unchecked((long)UInt64));
                    value.uint64 = new SafeCoTaskMemStruct<ulong>(ptr, false, new SizeT(8));
                    break;
                }
                case Fwp.FWP_DATA_TYPE.FWP_SECURITY_DESCRIPTOR_TYPE:
                {
                    // The blob's size field describes the security descriptor itself, not the blob struct.
                    var blob = new Fwp.FWP_BYTE_BLOB
                    {
                        size = GetSecurityDescriptorLength(SecurityDescriptor),
                        data = SecurityDescriptor
                    };
                    int blobSize = Marshal.SizeOf<Fwp.FWP_BYTE_BLOB>();
                    IntPtr blobPtr = Marshal.AllocHGlobal(blobSize);
                    allocations.Add(blobPtr);
                    Marshal.StructureToPtr(blob, blobPtr, false);
                    value.sd = new SafeCoTaskMemStruct<Fwp.FWP_BYTE_BLOB>(blobPtr, false,
                        new SizeT((uint)blobSize));
                    break;
                }
                default:
                    throw new WfpIsolationException("Unsupported WFP condition type: " + Type);
            }

            condition.conditionValue = value;
            return condition;
        }
    }

    [DllImport("iphlpapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ConvertInterfaceAliasToLuid(string interfaceAlias, out ulong interfaceLuid);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string stringSecurityDescriptor, uint stringSdRevision, out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint GetSecurityDescriptorLength(IntPtr securityDescriptor);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
