using System.Security.Cryptography;
using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class ContentUnlockFlowTests
{
    [TestMethod]
    public async Task ActiveSessionUnlocksWithoutCallingSystemAuthentication()
    {
        string active = LockedContentEnvelope.GenerateRecoveryKey(); int authenticated = 0, unlocked = 0;
        ContentUnlockFlow flow = new(() => active, _ => { authenticated++; return Task.FromResult<string?>(null); }, (key, _) => { Assert.AreEqual(active, key); unlocked++; return Task.CompletedTask; });
        Assert.AreEqual(active, await flow.TryAutomaticAsync(systemAvailable: true));
        Assert.AreEqual(0, authenticated); Assert.AreEqual(1, unlocked);
    }

    [TestMethod]
    public async Task WrongActiveKeyFallsBackToSystemAuthenticationBeforeRequestingManualRecovery()
    {
        string active = LockedContentEnvelope.GenerateRecoveryKey(), saved = LockedContentEnvelope.GenerateRecoveryKey(); List<string> calls = [];
        ContentUnlockFlow flow = new(() => active, _ => { calls.Add("system"); return Task.FromResult<string?>(saved); }, (key, _) =>
        {
            if (key == active) { calls.Add("active"); throw new CryptographicException("Different file key"); }
            Assert.AreEqual(saved, key); calls.Add("verified"); return Task.CompletedTask;
        });
        Assert.AreEqual(saved, await flow.TryAutomaticAsync(systemAvailable: true));
        Assert.AreEqual("active,system,verified", string.Join(',', calls));
    }

    [TestMethod]
    public async Task CancelingSystemAuthenticationDoesNotUnlockOrRepeatTheAutomaticPrompt()
    {
        int authenticated = 0, unlocked = 0;
        ContentUnlockFlow flow = new(() => null, _ => { authenticated++; return Task.FromResult<string?>(null); }, (_, _) => { unlocked++; return Task.CompletedTask; });
        Assert.IsNull(await flow.TryAutomaticAsync(systemAvailable: true));
        Assert.IsNull(await flow.TryAutomaticAsync(systemAvailable: true));
        Assert.AreEqual(1, authenticated); Assert.AreEqual(0, unlocked);
        Assert.IsNull(await flow.UnlockWithSystemAsync()); Assert.AreEqual(2, authenticated);
    }

    [TestMethod]
    public async Task UnavailableSystemAuthenticationStillAllowsAnAlreadyAuthorizedSession()
    {
        string active = LockedContentEnvelope.GenerateRecoveryKey(); int authenticated = 0;
        ContentUnlockFlow flow = new(() => active, _ => { authenticated++; return Task.FromResult<string?>(null); }, (_, _) => Task.CompletedTask);
        Assert.AreEqual(active, await flow.TryAutomaticAsync(systemAvailable: false)); Assert.AreEqual(0, authenticated);
        ContentUnlockFlow noSession = new(() => null, _ => throw new InvalidOperationException("Unavailable authentication must not be invoked"), (_, _) => throw new InvalidOperationException("Manual recovery must be explicit"));
        Assert.IsNull(await noSession.TryAutomaticAsync(systemAvailable: false));
    }

    [TestMethod]
    public async Task ManualRecoveryIsExplicitAndRejectsIncompleteKeysBeforeUnlocking()
    {
        int unlocked = 0; string key = LockedContentEnvelope.GenerateRecoveryKey();
        ContentUnlockFlow flow = new(() => null, _ => throw new InvalidOperationException("Manual recovery must not invoke system authentication"), (_, _) => { unlocked++; return Task.CompletedTask; });
        await Assert.ThrowsExactlyAsync<FormatException>(() => flow.UnlockWithRecoveryKeyAsync("EDZ2-incomplete"));
        Assert.AreEqual(0, unlocked); Assert.AreEqual(key, await flow.UnlockWithRecoveryKeyAsync(key)); Assert.AreEqual(1, unlocked);
    }

    [TestMethod]
    public async Task ARevokedSessionCannotUseALateAuthenticationResult()
    {
        using CancellationTokenSource lifetime = new(); int unlocked = 0;
        ContentUnlockFlow flow = new(() => null, _ => { lifetime.Cancel(); return Task.FromResult<string?>(LockedContentEnvelope.GenerateRecoveryKey()); }, (_, _) => { unlocked++; return Task.CompletedTask; });
        await Assert.ThrowsAsync<OperationCanceledException>(() => flow.TryAutomaticAsync(systemAvailable: true, lifetime.Token));
        Assert.AreEqual(0, unlocked);
    }

    [TestMethod]
    public void EndingTheSessionForgetsItsKeyAndActivityCannotRestoreIt()
    {
        UnlockedContentSession session = new(); session.ActivateRecoveryKey(LockedContentEnvelope.GenerateRecoveryKey());
        Assert.IsNotNull(session.RecoveryKey); session.End(); session.NoteActivity(); Assert.IsNull(session.RecoveryKey);
    }
}
