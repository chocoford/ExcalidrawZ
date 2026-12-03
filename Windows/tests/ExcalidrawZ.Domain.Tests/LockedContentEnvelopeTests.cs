using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class LockedContentEnvelopeTests
{
    // Independent Node crypto reference for the format in EncryptedContentEnvelope.swift:
    // recovery bytes 0..19, file key 32..63, salt 64..95, nonces 96..107/112..123.
    private const string ReferenceEnvelope = """
        {"magic":"EDZENC","version":1,"contentType":"file","contentID":"reference-drawing","algorithm":"AES-GCM-256",
        "recoveryKeyDerivation":{"algorithm":"HKDF-SHA256","salt":"QEFCQ0RFRkdISUpLTE1OT1BRUlNUVVZXWFlaW1xdXl8=","outputBytes":32},
        "recoveryWrappedFileKey":{"nonce":"YGFiY2RlZmdoaWpr","ciphertext":"5Iq2h2U2Hg7BQ3M3TO8mpoQpCyA84lxPFEXaP04DCdE=","tag":"75jOrE1y7QEHPl6a2YeGGw=="},
        "payload":{"nonce":"cHFyc3R1dnd4eXp7","ciphertext":"ElwWEqfN5WQKflgjCZ5pdxoqt40lOhaas5IIJ7pNoy/OuJyehqY/CYQhP0Nm4qWEjMN0XINPqRAd6pVoVClM+L7DIdpFa3DrFsD9dFvMulD638y3DhnSF1IbkHae","tag":"RdtFxPIMAEyJr+IT7xAP1Q=="}}
        """;

    [TestMethod]
    public void IndependentCryptoReferenceCanBeDecryptedAndMigratedWithoutChangingThePayload()
    {
        const string key = "EDZ2-000G-40R4-0M30-E209-185G-R38E-1W81-24GK";
        const string scene = """{"type":"excalidraw","version":2,"source":"reference","elements":[],"appState":{},"files":{}}""";
        byte[] original = Encoding.UTF8.GetBytes(ReferenceEnvelope);
        Assert.AreEqual(scene, Encoding.UTF8.GetString(LockedContentEnvelope.Decrypt(original, key, "file", "reference-drawing")));
        string next = LockedContentEnvelope.GenerateRecoveryKey();
        byte[] migrated = LockedContentEnvelope.Rewrap(original, key, next);
        Assert.AreEqual(scene, Encoding.UTF8.GetString(LockedContentEnvelope.Decrypt(migrated, next, "file", "reference-drawing")));
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(original)!["payload"], JsonNode.Parse(migrated)!["payload"]));
        Assert.Throws<CryptographicException>(() => LockedContentEnvelope.Decrypt(migrated, key));
    }

    [TestMethod]
    public void RecoveryKeyUsesMacFormatAndAcceptsAliases()
    {
        byte[] raw = Enumerable.Range(0, 20).Select(value => (byte)value).ToArray();
        string key = LockedContentEnvelope.FormatRecoveryKey(raw);
        Assert.AreEqual("EDZ2-000G-40R4-0M30-E209-185G-R38E-1W81-24GK", key);
        CollectionAssert.AreEqual(raw, LockedContentEnvelope.ParseRecoveryKey(key.ToLowerInvariant().Replace('0', 'o')));
    }

    [TestMethod]
    public void EncryptedSceneRecoversAndEnforcesIdentity()
    {
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        byte[] scene = Encoding.UTF8.GetBytes("中文 drawing");
        byte[] envelope = LockedContentEnvelope.Encrypt(scene, key, "file", "drawing-id");
        Assert.IsTrue(LockedContentEnvelope.IsLocked(envelope));
        Assert.AreEqual(new LockedContentEnvelope.Identity("file", "drawing-id"), LockedContentEnvelope.Inspect(envelope));
        CollectionAssert.AreEqual(scene, LockedContentEnvelope.Decrypt(envelope, key, "file", "drawing-id"));
        Assert.ThrowsExactly<CryptographicException>(() => LockedContentEnvelope.Decrypt(envelope, key, "file", "other-id"));
        Assert.Throws<CryptographicException>(() => LockedContentEnvelope.Decrypt(envelope, LockedContentEnvelope.GenerateRecoveryKey()));
    }

    [TestMethod]
    public void ModifiedCiphertextCannotBeRead()
    {
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        JsonObject envelope = JsonNode.Parse(LockedContentEnvelope.Encrypt("scene"u8, key, "file", "id"))!.AsObject();
        byte[] ciphertext = Convert.FromBase64String(envelope["payload"]!["ciphertext"]!.GetValue<string>());
        ciphertext[0] ^= 1;
        envelope["payload"]!["ciphertext"] = Convert.ToBase64String(ciphertext);
        Assert.Throws<CryptographicException>(() => LockedContentEnvelope.Decrypt(Encoding.UTF8.GetBytes(envelope.ToJsonString()), key));
        Assert.Throws<CryptographicException>(() => LockedContentEnvelope.Rewrap(Encoding.UTF8.GetBytes(envelope.ToJsonString()), key, LockedContentEnvelope.GenerateRecoveryKey()));
    }

    [TestMethod]
    [DataRow("payload")]
    [DataRow("recoveryWrappedFileKey")]
    [DataRow("recoveryKeyDerivation")]
    public void MissingEncryptedMetadataProducesARecoverableFormatError(string property)
    {
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        JsonObject envelope = JsonNode.Parse(LockedContentEnvelope.Encrypt("scene"u8, key, "file", "id"))!.AsObject();
        envelope[property] = null;
        byte[] broken = Encoding.UTF8.GetBytes(envelope.ToJsonString());
        Assert.ThrowsExactly<InvalidDataException>(() => LockedContentEnvelope.Inspect(broken));
        Assert.ThrowsExactly<InvalidDataException>(() => LockedContentEnvelope.Decrypt(broken, key));
    }

    [TestMethod]
    [DataRow("payload", "nonce", "not-base64")]
    [DataRow("payload", "tag", "AA==")]
    [DataRow("payload", "ciphertext", "not-base64")]
    [DataRow("recoveryWrappedFileKey", "ciphertext", "AA==")]
    [DataRow("recoveryKeyDerivation", "salt", "AA==")]
    public void MalformedEncryptedMetadataIsRejectedBeforeOpeningContent(string property, string field, string value)
    {
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        JsonObject envelope = JsonNode.Parse(LockedContentEnvelope.Encrypt("scene"u8, key, "file", "id"))!.AsObject();
        envelope[property]![field] = value;
        Assert.ThrowsExactly<InvalidDataException>(() => LockedContentEnvelope.Inspect(Encoding.UTF8.GetBytes(envelope.ToJsonString())));
    }
}
