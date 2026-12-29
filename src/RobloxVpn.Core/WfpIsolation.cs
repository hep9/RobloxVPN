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

    private const ulong PermitWeight = 0xF000000000000000UL;
    private const ulong BlockWeight = 0x1000000000000000UL;
    private const ushort SubLayerWeight = 0xFFFF;

    private static readonly Guid LayerV4 = Fwp.FWPM_LAYER_ALE_AUTH_CONNECT_V4;
    private static readonly Guid LayerV6 = Fwp.FWPM_LAYER_ALE_AUTH_CONNECT_V6;

    private enum FilterKind
    {
        UserPermitTcp, UserPermitUdp, UserBlockTcp, UserBlockUdp, LoopbackUser,
        DnsPermitTcp, DnsPermitUdp, DnsBlockTcp, DnsBlockUdp
    }

    /// <summary>
    /// Single source of truth for every filter installed by Apply() and for what IsApplied()
    /// verifies. The guard compares the live filter's action, weight, layer, flags and condition
    /// fields against this specification, so deleting a filter or re-adding it with the same key
    /// but a different action (for example replacing a block with a permit) is detected as
    /// isolation-missing instead of being accepted because the key merely exists.
    /// </summary>
    private sealed record FilterSpec(
        Guid Key, bool V4, FilterKind Kind, Fwp.FWP_ACTION_TYPE Action, ulong Weight,
        string Name, string Description)
    {
        public Guid Layer => V4 ? LayerV4 : LayerV6;
        public bool IsDns => Kind is FilterKind.DnsPermitTcp or FilterKind.DnsPermitUdp
            or FilterKind.DnsBlockTcp or FilterKind.DnsBlockUdp;
    }

    private static readonly FilterSpec[] FilterSpecs =
    {
        new(UserPermitTcpV4, true, FilterKind.UserPermitTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            $"RobloxVPN - {settingsName()} permit TCP over tunnel (IPv4)",
            "RobloxEnv may send TCP only through the WireGuard tunnel interface."),
        new(UserPermitUdpV4, true, FilterKind.UserPermitUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            $"RobloxVPN - {settingsName()} permit UDP over tunnel (IPv4)",
            "RobloxEnv may send UDP only through the WireGuard tunnel interface."),
        new(UserBlockTcpV4, true, FilterKind.UserBlockTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            $"RobloxVPN - {settingsName()} block TCP outside tunnel (IPv4)",
            "Blocks TCP from RobloxEnv unless it uses the WireGuard tunnel interface."),
        new(UserBlockUdpV4, true, FilterKind.UserBlockUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            $"RobloxVPN - {settingsName()} block UDP outside tunnel (IPv4)",
            "Blocks UDP from RobloxEnv unless it uses the WireGuard tunnel interface."),
        new(LoopbackV4, true, FilterKind.LoopbackUser, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            $"RobloxVPN - {settingsName()} permit loopback (IPv4)",
            "Allows RobloxEnv to reach local loopback services only (no LAN/internet egress)."),
        new(DnsPermitTcpV4, true, FilterKind.DnsPermitTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            "RobloxVPN - DNS TCP via tunnel (IPv4)",
            "DNS over TCP is permitted only through the WireGuard tunnel interface."),
        new(DnsPermitUdpV4, true, FilterKind.DnsPermitUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            "RobloxVPN - DNS UDP via tunnel (IPv4)",
            "DNS over UDP is permitted only through the WireGuard tunnel interface."),
        new(DnsBlockTcpV4, true, FilterKind.DnsBlockTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            "RobloxVPN - DNS TCP block off-tunnel (IPv4)",
            "Blocks DNS over TCP on every interface except the WireGuard tunnel."),
        new(DnsBlockUdpV4, true, FilterKind.DnsBlockUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            "RobloxVPN - DNS UDP block off-tunnel (IPv4)",
            "Blocks DNS over UDP on every interface except the WireGuard tunnel."),
        new(UserPermitTcpV6, false, FilterKind.UserPermitTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            $"RobloxVPN - {settingsName()} permit TCP over tunnel (IPv6)",
            "RobloxEnv may send TCP only through the WireGuard tunnel interface."),
        new(UserPermitUdpV6, false, FilterKind.UserPermitUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            $"RobloxVPN - {settingsName()} permit UDP over tunnel (IPv6)",
            "RobloxEnv may send UDP only through the WireGuard tunnel interface."),
        new(UserBlockTcpV6, false, FilterKind.UserBlockTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            $"RobloxVPN - {settingsName()} block TCP outside tunnel (IPv6)",
            "Blocks TCP from RobloxEnv unless it uses the WireGuard tunnel interface."),
        new(UserBlockUdpV6, false, FilterKind.UserBlockUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            $"RobloxVPN - {settingsName()} block UDP outside tunnel (IPv6)",
            "Blocks UDP from RobloxEnv unless it uses the WireGuard tunnel interface."),
        new(LoopbackV6, false, FilterKind.LoopbackUser, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            $"RobloxVPN - {settingsName()} permit loopback (IPv6)",
            "Allows RobloxEnv to reach local loopback services only (no LAN/internet egress)."),
        new(DnsPermitTcpV6, false, FilterKind.DnsPermitTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            "RobloxVPN - DNS TCP via tunnel (IPv6)",
            "DNS over TCP is permitted only through the WireGuard tunnel interface."),
        new(DnsPermitUdpV6, false, FilterKind.DnsPermitUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT, PermitWeight,
            "RobloxVPN - DNS UDP via tunnel (IPv6)",
            "DNS over UDP is permitted only through the WireGuard tunnel interface."),
        new(DnsBlockTcpV6, false, FilterKind.DnsBlockTcp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            "RobloxVPN - DNS TCP block off-tunnel (IPv6)",
            "Blocks DNS over TCP on every interface except the WireGuard tunnel."),
        new(DnsBlockUdpV6, false, FilterKind.DnsBlockUdp, Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK, BlockWeight,
            "RobloxVPN - DNS UDP block off-tunnel (IPv6)",
            "Blocks DNS over UDP on every interface except the WireGuard tunnel.")
    };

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

                foreach (var spec in FilterSpecs)
                {
                    if (!includeDns && spec.IsDns) continue;
                    AddFilter(spec, sidSecurityDescriptor, tunnelLuid, providerGuidPtr, spec.Action);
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

    private static Condition[] BuildConditions(FilterSpec spec, IntPtr sidSd, ulong tunnelLuid)
    {
        var userSidCondition = Condition.UserSid(sidSd);
        var tunnelCondition = Condition.InterfaceLuid(tunnelLuid);
        var portCondition = Condition.RemotePort(53);
        return spec.Kind switch
        {
            FilterKind.UserPermitTcp => new[] { userSidCondition, tunnelCondition, Condition.Protocol(ProtocolType.Tcp) },
            FilterKind.UserPermitUdp => new[] { userSidCondition, tunnelCondition, Condition.Protocol(ProtocolType.Udp) },
            FilterKind.UserBlockTcp => new[] { userSidCondition, Condition.Protocol(ProtocolType.Tcp) },
            FilterKind.UserBlockUdp => new[] { userSidCondition, Condition.Protocol(ProtocolType.Udp) },
            // Roblox and its support processes use local loopback IPC. Loopback stays inside
            // this machine and is not an egress path, so it is permitted for RobloxEnv.
            FilterKind.LoopbackUser => new[] { userSidCondition, Condition.LoopbackFlag() },
            FilterKind.DnsPermitTcp => new[] { tunnelCondition, portCondition, Condition.Protocol(ProtocolType.Tcp) },
            FilterKind.DnsPermitUdp => new[] { tunnelCondition, portCondition, Condition.Protocol(ProtocolType.Udp) },
            FilterKind.DnsBlockTcp => new[] { portCondition, Condition.Protocol(ProtocolType.Tcp) },
            FilterKind.DnsBlockUdp => new[] { portCondition, Condition.Protocol(ProtocolType.Udp) },
            _ => throw new WfpIsolationException("Unsupported WFP filter kind: " + spec.Kind)
        };
    }

    private void AddFilter(FilterSpec spec, IntPtr sidSd, ulong tunnelLuid, IntPtr providerGuidPtr,
        Fwp.FWP_ACTION_TYPE action)
    {
        Guid key = spec.Key;
        Guid layer = spec.Layer;
        ulong weight = spec.Weight;
        IntPtr providerGuidPtrForFilter = providerGuidPtr;
        Condition[] conditions = BuildConditions(spec, sidSd, tunnelLuid);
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
                displayData = new Fwp.FWPM_DISPLAY_DATA0 { name = spec.Name, description = spec.Description },
                flags = Fwp.FWPM_FILTER_FLAG.FWPM_FILTER_FLAG_PERSISTENT,
                providerKey = providerGuidPtrForFilter,
                layerKey = layer,
                subLayerKey = SubLayerKey,
                weight = weightValue,
                numFilterConditions = (uint)conditions.Length,
                filterCondition = conditionArray,
                action = new Fwp.FWPM_ACTION0 { type = action }
            };

            var err = Fwp.FwpmFilterAdd0(_engine, ref filter, default, out _);
            if (err.Failed)
                throw new WfpIsolationException($"Could not add WFP filter '{spec.Name}': {err}");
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

    /// <summary>
    /// True only when every expected filter (or every account filter when includeDns=false)
    /// exists AND still matches its expected action, weight, layer, persistent flag and
    /// condition fields. Existence alone is not enough: an attacker with WFP access could
    /// delete a block filter and re-add a filter with the same key but a permit action.
    /// </summary>
    public bool IsApplied(bool includeDns = true)
    {
        foreach (var spec in FilterSpecs)
        {
            if (!includeDns && spec.IsDns) continue;
            var key = spec.Key;
            var err = Fwp.FwpmFilterGetByKey0(_engine, ref key, out var filter);
            using (filter)
            {
                if (err.Failed) return false;
                if (!MatchesSpec(filter, spec)) return false;
            }
        }
        return true;
    }

    private static bool MatchesSpec(Fwp.FWPM_FILTER0 filter, FilterSpec spec)
    {
        if (filter.action.type != spec.Action) return false;
        if (filter.layerKey != spec.Layer || filter.subLayerKey != SubLayerKey) return false;
        if ((filter.flags & Fwp.FWPM_FILTER_FLAG.FWPM_FILTER_FLAG_PERSISTENT) ==
            Fwp.FWPM_FILTER_FLAG.FWPM_FILTER_FLAG_NONE) return false;
        if (filter.weight.GetValue() is not ulong weight || weight != spec.Weight) return false;

        var expected = BuildConditions(spec, IntPtr.Zero, 0);
        if (filter.numFilterConditions != (uint)expected.Length) return false;
        var actual = filter.FilterConditions;
        if (actual == null) return false;
        int i = 0;
        foreach (var condition in actual)
        {
            if (i >= expected.Length) return false;
            if (condition.fieldKey != expected[i].Field) return false;
            if (condition.matchType != expected[i].MatchType) return false;
            i++;
        }
        return i == expected.Length;
    }

    /// <summary>Diagnostic-only: delete one installed filter, simulating a WFP tamper.</summary>
    public void TamperDeleteForTest(int filterIndex)
    {
        ThrowIfDisposed();
        if (filterIndex < 0 || filterIndex >= FilterSpecs.Length)
            throw new ArgumentOutOfRangeException(nameof(filterIndex));
        var key = FilterSpecs[filterIndex].Key;
        var err = Fwp.FwpmFilterDeleteByKey0(_engine, ref key);
        if (err.Failed)
            throw new WfpIsolationException($"Could not delete WFP filter {filterIndex} for the tamper test: {err}");
    }

    /// <summary>
    /// Diagnostic-only: replace a block filter with a permit filter using the same key, weight
    /// and conditions (action tamper). IsApplied() must report the isolation as missing.
    /// </summary>
    public void TamperReplaceBlockWithPermitForTest(AppSettings settings, ulong tunnelLuid, int filterIndex)
    {
        ThrowIfDisposed();
        if (filterIndex < 0 || filterIndex >= FilterSpecs.Length)
            throw new ArgumentOutOfRangeException(nameof(filterIndex));
        var spec = FilterSpecs[filterIndex];
        if (spec.Action != Fwp.FWP_ACTION_TYPE.FWP_ACTION_BLOCK)
            throw new InvalidOperationException("Only block filters can be replaced with a permit for this tamper test.");

        var key = spec.Key;
        var delete = Fwp.FwpmFilterDeleteByKey0(_engine, ref key);
        if (delete.Failed)
            throw new WfpIsolationException($"Could not delete WFP filter {filterIndex} for the tamper test: {delete}");

        IntPtr sidSd = IntPtr.Zero;
        IntPtr providerGuidPtr = Marshal.AllocHGlobal(16);
        try
        {
            if (string.IsNullOrWhiteSpace(settings.EnvironmentSid))
                throw new WfpIsolationException("The environment account SID is not configured.");
            sidSd = BuildUserSecurityDescriptor(new SecurityIdentifier(settings.EnvironmentSid).Value);
            Marshal.StructureToPtr(ProviderKey, providerGuidPtr, false);
            AddFilter(spec, sidSd, tunnelLuid, providerGuidPtr,
                Fwp.FWP_ACTION_TYPE.FWP_ACTION_PERMIT);
        }
        finally
        {
            if (sidSd != IntPtr.Zero) Marshal.FreeHGlobal(sidSd);
            Marshal.FreeHGlobal(providerGuidPtr);
        }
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
