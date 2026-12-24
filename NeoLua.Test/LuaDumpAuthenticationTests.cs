using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaDumpAuthenticationTests
	{
		// Keep the raw signer and verifier private to the engine.
		private static Func<T, TResult> Bind<T, TResult>(Lua engine, string name)
		{
			var method = typeof(Lua).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
			Assert.IsNotNull(method, $"Missing private Lua.{name}");
			Assert.IsTrue(method.IsPrivate);
			return method.CreateDelegate<Func<T, TResult>>(engine);
		}

		private static string Seal(Lua engine, byte[] payload)
			=> Bind<byte[], string>(engine, "SealDump")(payload);

		private static byte[] Open(Lua engine, string frame)
			=> Bind<string, byte[]>(engine, "OpenDump")(frame);

		[TestMethod]
		public void ExistingConstructorsDisableDumps()
		{
			using var defaults = new Lua();
			using var numeric = new Lua(LuaIntegerType.Int32, LuaFloatType.Float);
			foreach (var engine in new[] { defaults, numeric })
			{
				Assert.IsFalse(engine.DumpEnabled);
				Assert.ThrowsExactly<InvalidDataException>(() => Seal(engine, new byte[] { 1 }));
				Assert.ThrowsExactly<InvalidDataException>(() => Open(engine, "\u001bLua"));
			}
		}

		[TestMethod]
		[DataRow(0)]
		[DataRow(31)]
		[DataRow(33)]
		public void KeyLengthIsMandatory(int length)
		{
			var key = new byte[length];
			Assert.ThrowsExactly<ArgumentException>(() => new Lua(key));
			Assert.ThrowsExactly<ArgumentException>(() => new Lua(LuaIntegerType.Int32, LuaFloatType.Float, key));
		}

		[TestMethod]
		public void KeyIsCopiedSurvivesClearAndExpiresOnDispose()
		{
			var key = RandomNumberGenerator.GetBytes(32);
			using var producer = new Lua(key);
			using var receiver = new Lua(LuaIntegerType.Int64, LuaFloatType.Double, key);
			Array.Clear(key);
			using var other = new Lua(key);
			producer.Clear();
			Assert.IsTrue(producer.DumpEnabled);
			byte[] payload = { 0, 27, 128, 255 };
			var frame = Seal(producer, payload);
			producer.Dispose();
			Assert.IsFalse(producer.DumpEnabled);
			Assert.ThrowsExactly<InvalidDataException>(() => Seal(producer, payload));
			Assert.ThrowsExactly<InvalidDataException>(() => Open(producer, frame));
			Assert.ThrowsExactly<InvalidDataException>(() => Open(other, frame));
			CollectionAssert.AreEqual(payload, Open(receiver, frame));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ClrBindingCannotAccessTheKeyOrSignArbitraryBytes(bool enabled)
		{
			using var lua = enabled ? new Lua(new byte[32]) : new Lua();
			var env = lua.CreateEnvironment();
			env["engine"] = env.Lua;
			env["candidate"] = RandomNumberGenerator.GetBytes(32);
			var result = env.DoChunk(@"
				local read, key = pcall(function() return engine.dumpKey end)
				local write = pcall(function() engine.dumpKey = candidate end)
				local enable = pcall(function() engine.DumpEnabled = true end)
				local sign = pcall(function() return engine:SealDump(candidate) end)
				return read and key ~= nil, write, enable, sign", "access.lua");
			Assert.AreEqual(4, result.Count);
			foreach (var value in result.Values)
				Assert.AreEqual(false, value);
			Assert.AreEqual(enabled, lua.DumpEnabled);
			if (enabled)
			{
				using var receiver = new Lua(new byte[32]);
				CollectionAssert.AreEqual(new byte[] { 1 }, Open(receiver, Seal(lua, new byte[] { 1 })));
			}
		}

		[TestMethod]
		public void MatchingKeyRequiresMatchingNumberTypes()
		{
			var key = new byte[32];
			using var producer = new Lua(LuaIntegerType.Int32, LuaFloatType.Float, key);
			using var otherInteger = new Lua(LuaIntegerType.Int64, LuaFloatType.Float, key);
			using var otherFloat = new Lua(LuaIntegerType.Int32, LuaFloatType.Double, key);
			var frame = Seal(producer, new byte[] { 4 });
			Assert.ThrowsExactly<InvalidDataException>(() => Open(otherInteger, frame));
			Assert.ThrowsExactly<InvalidDataException>(() => Open(otherFloat, frame));
			CollectionAssert.AreEqual(new byte[] { 4 }, Open(producer, frame));
		}

		[TestMethod]
		public void EntireFrameIsAuthenticatedAndHeadersAreCheckedEvenWithAValidTag()
		{
			var key = RandomNumberGenerator.GetBytes(32);
			using var lua = new Lua(key);
			var frame = Seal(lua, new byte[] { 7, 9 });
			Assert.AreEqual('\u001b', frame[0]);
			var bytes = Convert.FromBase64String(frame.Substring(1));
			Assert.AreEqual(frame, "\u001b" + Convert.ToBase64String(bytes));
			var signed = bytes.AsSpan(0, bytes.Length - 32);
			var tag = bytes.AsSpan(signed.Length);
			Assert.IsTrue(tag.SequenceEqual(HMACSHA256.HashData(key, signed)));
			for (int i = 0; i < bytes.Length; i++)
			{
				bytes[i] ^= 1;
				Assert.ThrowsExactly<InvalidDataException>(() => Open(lua, "\u001b" + Convert.ToBase64String(bytes)));
				bytes[i] ^= 1;
			}
			// A compatible host can also receive a valid MAC from a different format or code generator.
			for (int i = 0; i < 16; i++)
			{
				bytes[i] ^= 1;
				HMACSHA256.HashData(key, signed, tag);
				Assert.ThrowsExactly<InvalidDataException>(() => Open(lua, "\u001b" + Convert.ToBase64String(bytes)));
				bytes[i] ^= 1;
			}
		}

		[TestMethod]
		public void RejectsWhitespaceTrailingBytesTruncationAndNonCanonicalPaddingBits()
		{
			using var lua = new Lua(new byte[32]);
			var frame = Seal(lua, new byte[] { 1 });
			const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
			var alias = frame.Substring(0, frame.Length - 3) + alphabet[alphabet.IndexOf(frame[^3]) + 1] + "==";
			CollectionAssert.AreEqual(Convert.FromBase64String(frame.Substring(1)), Convert.FromBase64String(alias.Substring(1)));
			foreach (var invalid in new[] { alias, frame.Insert(5, "  \r\n"), frame + "AAAA", frame[..^4],
				frame[..^1], frame.Substring(1), "x" + frame.Substring(1), "\u001bLua", "\u001b", "", null })
				Assert.ThrowsExactly<InvalidDataException>(() => Open(lua, invalid));
		}

		[TestMethod]
		public void EncodedLimitAppliesToBothDirections()
		{
			using var lua = new Lua(new byte[32]);
			const int maxPayload = 12582861; // 16 MiB including ESC, Base64 expansion, header and tag.
			var frame = Seal(lua, new byte[maxPayload]);
			Assert.AreEqual(maxPayload, Open(lua, frame).Length);
			Assert.ThrowsExactly<InvalidDataException>(() => Seal(lua, new byte[maxPayload + 1]));
			Assert.ThrowsExactly<InvalidDataException>(() => Open(lua, frame + "AAAA"));
		}
	}
}
