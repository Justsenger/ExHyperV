using System.Runtime.InteropServices;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ExHyperV.Services.HostProductTypeService;
using static ExHyperV.Services.HostIovState;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostIovTests
{
    [TestMethod]
    public void RouteAndWritesRespectPlatformAndProduct()
    {
        foreach (var arch in Enum.GetValues<Architecture>())
        foreach (int build in new[] { 0, 14392, 14393, 17134, 17763, 18362, 19041, 20348, 21999, 22000, 22631, 26100, 26300, 28000, 29531 })
        foreach (var product in new[] { null, "unknown", "WinNT", "ServerNT", "LanmanNT" })
        {
            var expected = (arch, build, product) switch
            {
                (_, < 14393, _) => Unsupported,
                (Architecture.X64 or Architecture.Arm64, _, "ServerNT" or "LanmanNT") => NativeServer,
                (Architecture.X64, >= 22000, "WinNT") => EnabledViaRegistry,
                (Architecture.X64 or Architecture.Arm64, _, "WinNT") => EnabledViaBcd,
                _ => Unsupported
            };
            var actual = IovRoute(arch, build >= 14393, build >= 22000, product);
            Assert.AreEqual(expected, actual, $"{arch} {build} {product}");
            var calls = new List<string>();
            ApiResponse Record(string call) { calls.Add(call); return ApiResponse.Ok(); }
            ApiResponse Change(bool on) => ChangeIov(actual, on, x => Record("R" + x), x => Record("B" + x));
            Assert.AreEqual(expected != Unsupported, Change(true).Success);
            Assert.AreEqual(expected != Unsupported, Change(false).Success);
            Assert.AreEqual(expected switch
            {
                EnabledViaRegistry => "RTrueRFalseBFalse",
                EnabledViaBcd => "BTrueRFalseBFalse",
                _ => ""
            }, string.Concat(calls));
        }
    }

    [TestMethod]
    public void EffectiveSourceAndPartialCleanup()
    {
        ApiResponse<string> Bcd() => ApiResponse<string>.Ok("ServerNT");
        Assert.AreEqual(EnabledViaRegistry, ReadIovState(EnabledViaRegistry, 1, () => throw new InvalidOperationException()).Data);
        Assert.AreEqual(EnabledViaBcd, ReadIovState(EnabledViaRegistry, "1", Bcd).Data);
        Assert.AreEqual(EnabledViaBcd, ReadIovState(EnabledViaBcd, 1, Bcd).Data);
        Assert.AreEqual(Disabled, ReadIovState(EnabledViaBcd, 1, ApiResponse<string>.Empty).Data);
        Assert.IsFalse(ReadIovState(EnabledViaRegistry, null, () => ApiResponse<string>.Fail("read")).Success);
        bool attempted = false;
        var failure = ChangeIov(EnabledViaRegistry, false, _ => ApiResponse.Fail("registry"),
            _ => { attempted = true; return ApiResponse.Ok(); });
        Assert.IsTrue(attempted);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, failure.ErrorKind);
    }

    [TestMethod]
    public void BcdStringRoundTripAndMissingDelete()
    {
        var session = new Session();
        Assert.IsTrue(BcdStoreClient.ReadString(() => session).IsEmpty);
        Assert.IsTrue(BcdStoreClient.SetString("ServerNT", () => session).Success);
        Assert.AreEqual("ServerNT", BcdStoreClient.ReadString(() => session).Data);
        Assert.IsTrue(BcdStoreClient.Delete(() => session).Success);
        Assert.IsTrue(BcdStoreClient.Delete(() => session).Success);
        Assert.AreEqual(1, session.Deletes);
        Assert.AreEqual(5, session.Disposals);
    }

    [TestMethod]
    public void BcdVerificationRejectsMissingMismatchAndIndeterminate()
    {
        var session = new Session { Ignore = true };
        ApiResponse Set() => BcdStoreClient.SetString("ServerNT", () => session);
        Assert.AreEqual(ApiErrorKind.Conflict, Set().ErrorKind);
        session.Value = "WinNT";
        Assert.AreEqual(ApiErrorKind.Conflict, Set().ErrorKind);
        Assert.AreEqual(ApiErrorKind.Conflict, BcdStoreClient.Delete(() => session).ErrorKind);
        session.Unreadable = true;
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, Set().ErrorKind);
        Assert.IsFalse(BcdStoreClient.Delete(() => session).Success);
        Assert.AreEqual(1, session.Deletes);
        Assert.AreEqual(ApiErrorKind.InvalidArgument, BcdStoreClient.SetString("other", () => session).ErrorKind);
    }

    [TestMethod]
    public void ResolveIovPending_UsesRuntimeStateWhenAvailableAndFallsBackSafely()
    {
        // Cross-restart runtime active check (x64 + Hyper-V + IOMMU available).
        Assert.AreEqual(HostIovPendingKind.Enable,
            ResolveIovPending(EnabledViaRegistry, runtimeActive: false, HostIovPendingKind.None));
        Assert.AreEqual(HostIovPendingKind.None,
            ResolveIovPending(EnabledViaRegistry, runtimeActive: true, HostIovPendingKind.Enable));
        Assert.AreEqual(HostIovPendingKind.Disable,
            ResolveIovPending(Disabled, runtimeActive: true, HostIovPendingKind.None));
        Assert.AreEqual(HostIovPendingKind.None,
            ResolveIovPending(Disabled, runtimeActive: false, HostIovPendingKind.Disable));

        // When IOMMU is unavailable or on ARM64 (runtimeActive == null), never falsely report pending unless toggled in session.
        Assert.AreEqual(HostIovPendingKind.None,
            ResolveIovPending(EnabledViaRegistry, runtimeActive: null, HostIovPendingKind.None));
        Assert.AreEqual(HostIovPendingKind.Enable,
            ResolveIovPending(EnabledViaBcd, runtimeActive: null, HostIovPendingKind.Enable));
        Assert.AreEqual(HostIovPendingKind.None,
            ResolveIovPending(Disabled, runtimeActive: null, HostIovPendingKind.Enable));
        Assert.AreEqual(HostIovPendingKind.Disable,
            ResolveIovPending(Disabled, runtimeActive: null, HostIovPendingKind.Disable));

        // NativeServer and Unsupported never show pending restart.
        Assert.AreEqual(HostIovPendingKind.None,
            ResolveIovPending(NativeServer, runtimeActive: false, HostIovPendingKind.Enable));
        Assert.AreEqual(HostIovPendingKind.None,
            ResolveIovPending(Unsupported, runtimeActive: true, HostIovPendingKind.Disable));
    }

    private sealed class Session : BcdStoreClient.ISession
    {
        internal string? Value;
        internal bool Ignore, Unreadable;
        internal int Deletes, Disposals;
        public ApiResponse<ulong> Read(uint element) => throw new NotSupportedException();
        public ApiResponse Write(uint element, ulong value) => throw new NotSupportedException();
        public ApiResponse<string> ReadString(uint element)
        {
            Assert.AreEqual(0x22000112u, element);
            return Unreadable ? ApiResponse<string>.Fail("read") : ApiResponse<string>.Ok(Value);
        }
        public ApiResponse SetString(uint element, string value)
        {
            Assert.AreEqual(0x22000112u, element);
            if (!Ignore) Value = value;
            return ApiResponse.Ok();
        }
        public ApiResponse Delete(uint element)
        {
            Assert.AreEqual(0x22000112u, element);
            Deletes++;
            if (!Ignore) Value = null;
            return ApiResponse.Ok();
        }
        public void Dispose() => Disposals++;
    }
}
