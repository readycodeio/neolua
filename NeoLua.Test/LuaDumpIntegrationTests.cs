using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaDumpIntegrationTests : TestHelper
	{
		private static Lua Keyed(byte id = 1)
		{
			var key = new byte[32];
			key[0] = id;
			return new Lua(key);
		}

		private static string Dump(string source)
		{
			using var lua = Keyed();
			var result = lua.CreateEnvironment().DoChunk("return string.dump(" + source + ")", "producer.lua");
			Assert.AreEqual(1, result.Count);
			return (string)result[0];
		}

		[TestMethod]
		public void ReloadedFunctionDeconstructsTheSuppliedValue()
		{
			var bytes = Dump("function(pair) local a, b = pair return a, b end");
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env["bytes"] = bytes;
			env["pair"] = (7, "seven");
			TestResult(env.DoChunk("return assert(load(bytes))(pair)", "load.lua"), 7, "seven");
		}

		[TestMethod]
		public void TypedAssignmentStillPadsWithNilAfterReload()
		{
			var bytes = Dump("function() local a : string, b = 'hello' return a, b end");
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env["bytes"] = bytes;
			TestResult(env.DoChunk("return assert(load(bytes))()", "load.lua"), "hello", null);
		}

		[TestMethod]
		public void DefaultsRejectBinaryButAllowText()
		{
			TestCode(@"
				local ok, message = pcall(string.dump, function() return 1 end)
				local calls = 0
				local f, reason = load(function()
					calls = calls + 1
					if calls > 1 then error('read beyond header') end
					return '\27'
				end)
				return ok, type(message), f, type(reason), calls, load('return 42')() == 42",
				false, "string", null, "string", 1, true);
		}

		[TestMethod]
		public void FreshEngineRebuildsSitesAndCanDumpAgain()
		{
			var bytes = Dump("function(x) return x * 2, x + 1 end");
			Assert.AreEqual((char)27, bytes[0]);
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env["bytes"] = bytes;
			TestResult(env.DoChunk(@"
				local restored = assert(load(bytes))
				local dump = string.dump
				local copy = assert(load(dump(restored, true), 'copy', 'b'))
				local a,b = restored(20)
				local c,d = copy(3)
				return a == 40, b == 21, c == 6, d == 4", "receiver.lua"), true, true, true, true);
		}

		[TestMethod]
		public void BinaryReaderCanSplitEveryByte()
		{
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env["bytes"] = Dump("function(...) return ... end");
			TestResult(env.DoChunk(@"
				local i = 0
				local copy = assert(load(function()
					i = i + 1
					return bytes:sub(i, i)
				end, nil, 'bt'))
				return copy('abc',nil,false,nil)", "reader.lua"), "abc", null, false, null);
		}

		[TestMethod]
		public void FileRespectsModeAndRuntimeKey()
		{
			var path = Path.GetTempFileName();
			try
			{
				File.WriteAllText(path, Dump("function(x) return x end"));
				using var lua = Keyed();
				var env = lua.CreateEnvironment();
				env["path"] = path;
				TestResult(env.DoChunk(@"
					local bad, err = loadfile(path,'t')
					return bad, type(err), assert(loadfile(path,'b'))('abc')", "file.lua"), null, "string", "abc");
				using var disabled = new Lua();
				var other = disabled.CreateEnvironment();
				other["path"] = path;
				TestResult(other.DoChunk("local f,err=loadfile(path); return f,type(err)", "disabled.lua"), null, "string");
				File.WriteAllText(path, "return 'text'");
				TestResult(other.DoChunk("return assert(loadfile(path))()", "text.lua"), "text");
			}
			finally { File.Delete(path); }
		}

		[TestMethod]
		public void RejectsWrongKeyDamagedInputAndTextOnlyMode()
		{
			var bytes = Dump("function(x) return x end");
			using var lua = Keyed();
			using var wrong = Keyed(2);
			using var disabled = new Lua();
			foreach (var pair in new[] { (wrong, bytes), (disabled, bytes), (lua, bytes[..^1]),
				(lua, bytes + "x"), (lua, bytes[..5] + "!" + bytes[6..]) })
			{
				var env = pair.Item1.CreateEnvironment();
				env["bytes"] = pair.Item2;
				TestResult(env.DoChunk("local f,e = load(bytes); return f, type(e)", "bad.lua"), null, "string");
			}
			var keyed = lua.CreateEnvironment();
			keyed["bytes"] = bytes;
			TestResult(keyed.DoChunk("return load(bytes, 'source', 't')", "mode.lua"),
				null, "attempt to load a binary chunk (mode is 't')");
		}

		[TestMethod]
		public void RejectsForeignFunctionsAndCapturedState()
		{
			using var owner = Keyed();
			using var consumer = Keyed();
			var env = consumer.CreateEnvironment();
			env["foreign"] = owner.CreateEnvironment().DoChunk("return function(x) return x end", "other.lua")[0];
			env["host"] = (Func<int>)(() => 3);
			TestResult(env.DoChunk(@"
				local n = 21
				local function rejected(f)
					local ok, err = pcall(string.dump, f)
					return not ok and type(err) == 'string'
				end
				return rejected(print), rejected(host), rejected(foreign), rejected(function() return n end)",
				"reject.lua"), true, true, true, true);
		}

		[TestMethod]
		public void SupportsLuaLibraryLookupAndTruthyStrip()
		{
			using var lua = Keyed();
			var result = lua.CreateEnvironment().DoChunk(@"
				local key = 'dump'
				local function double(x) return x * 2 end
				local unstripped = assert(load(string.dump(double, false)))
				local stripped = assert(load(string[key](double, 0)))
				return unstripped, stripped, string.dump == string.dump", "lookup.lua");
			Assert.AreEqual("double", ((Delegate)result[0]).Method.Name);
			Assert.AreEqual("lua", ((Delegate)result[1]).Method.Name);
			Assert.AreEqual(true, result[2]);
		}

		[TestMethod]
		public void SupportsConditionalsLiteralsAndBinaryStringSlices()
		{
			using var lua = Keyed();
			TestResult(lua.CreateEnvironment().DoChunk(@"
				local function choose(x)
					if x then return -x, 1.5, 'abc', nil end
					return false
				end
				local bytes = string.dump(choose)
				local f = assert(load(bytes:sub(1,7) .. bytes:sub(8)))
				local a,b,c,d = f(3)
				return f(false), a == -3, b == 1.5, c, d", "branches.lua"), false, true, true, "abc", null);
		}

		[TestMethod]
		public void RejectsNestedFunctionsAndGlobals()
		{
			using var lua = Keyed();
			TestResult(lua.CreateEnvironment().DoChunk(@"
				local nested = pcall(string.dump, function() return function() end end)
				local global = pcall(string.dump, function() return x end)
				return nested, global", "nested.lua"), false, false);
		}

		[TestMethod]
		public void OversizedReaderStopsBeforeNextPiece()
		{
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env["piece"] = new string('a', Lua.MaxDumpLength);
			TestResult(env.DoChunk(@"
				local calls = 0
				local f,e = load(function()
					calls = calls + 1
					if calls == 1 then return '\27' end
					if calls == 2 then return piece end
				end)
				return f, type(e), calls", "size.lua"), null, "string", 2);
		}

		[TestMethod]
		public void CallerPolicyAlsoAppliesToPreviouslyCompiledFunctions()
		{
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env.DoChunk("f = function(x) return x end; saved = string.dump; bytes = saved(f)", "first.lua");
			var options = new LuaCompileOptions { DynamicSandbox = value => value };
			var restricted = lua.CompileChunk(@"
				local ok = pcall(saved, f)
				local fn, err = load(bytes)
				return ok, fn, type(err)", "restricted.lua", options);
			TestResult(restricted.Run(env), false, null, "string");
			TestResult(env.DoChunk("return type(saved(f))", "after.lua"), "string");
			using var other = new Lua();
			var foreign = other.CreateEnvironment();
			foreign["f"] = env["f"];
			foreign["saved"] = env["saved"];
			TestResult(foreign.DoChunk("local ok = pcall(saved,f); return ok", "foreign.lua"), false);
		}

		[TestMethod]
		public void CoroutineUsesTheCurrentResumerOnBothSidesOfAYield()
		{
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env.DoChunk(@"
				local f = function(x) return x end
				local saved = string.dump
				co = coroutine.create(function()
					local first = pcall(saved, f)
					coroutine.yield(first)
					local second = pcall(saved, f)
					return second
				end)", "setup.lua");
			var options = new LuaCompileOptions { DynamicSandbox = value => value };
			var restricted = lua.CompileChunk("return coroutine.resume(co)", "restricted.lua", options);
			TestResult(restricted.Run(env), true, false);
			TestResult(env.DoChunk("return coroutine.resume(co)", "again.lua"), true, true);
		}

		[TestMethod]
		public void CustomPolicyBlocksBinaryLoadAndDump()
		{
			using var lua = Keyed();
			var env = lua.CreateEnvironment();
			env.DefaultCompileOptions = new LuaCompileOptions { DynamicSandbox = value => value };
			env["bytes"] = Dump("function(x) return x end");
			TestResult(env.DoChunk(@"
				local ok = pcall(string.dump, function(x) return x end)
				local f, err = load(bytes)
				return ok, f, type(err)", "sandbox.lua"), false, null, "string");
		}
	}
}
