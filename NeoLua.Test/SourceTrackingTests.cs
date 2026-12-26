using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class SourceTrackingTests : TestHelper
	{
		[TestMethod]
		public void SettingIsCompiledIntoEachChunk()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var options = new LuaCompileOptions { TrackSourceLocations = false };
			const string script = """
				local function caller()
					local info = debug.getinfo(1, "l")
					return info and info.currentline
				end
				return caller(), debug.getinfo(caller, "S").what
				""";
			var untracked = lua.CompileChunk(script, "caller.lua", options);
			options.TrackSourceLocations = true;
			var tracked = lua.CompileChunk(script, "caller.lua", options);
			TestResult(untracked.Run(env), null, "Lua");
			TestResult(tracked.Run(env), 2, "Lua");
			TestResult(untracked.Run(env), null, "Lua");
		}

		[TestMethod]
		public void UntrackedCallSitesOmitFrameUpdates()
		{
			using var lua = new Lua { PrintExpressionTree = new StringWriter() };
			var env = lua.CreateEnvironment();
			env.DefaultCompileOptions = new LuaCompileOptions { TrackSourceLocations = false };
			TestResult(env.DoChunk("""
				local t = {n = 4}
				local function f(x) return x.n end
				t.n = f(t) + math.abs(-1)
				return t.n
				""", "calls.lua"), 5);
			Assert.IsFalse(lua.PrintExpressionTree.ToString().Contains("LuaCallFrame", StringComparison.Ordinal));
		}

		[TestMethod]
		public void LoadersUseTheEnvironmentSettingAndSeparateCachedCode()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var options = env.DefaultCompileOptions = new LuaCompileOptions { TrackSourceLocations = false };
			var directory = Directory.CreateTempSubdirectory("tracking-");
			try
			{
				const string body = "return debug.getinfo(1, 'l') ~= nil";
				var file = Path.Combine(directory.FullName, "sample.lua");
				File.WriteAllText(file, body);
				env.LuaPackage.path = Path.Combine(directory.FullName, "?.lua");
				env["file"] = file;
				env["body"] = body;
				const string script = """
					package.loaded.sample = nil
					local module = require('sample')
					return module, assert(loadfile(file))(), assert(load(body))()
					""";
				TestResult(env.DoChunk(script, "loader.lua"), false, false, false);
				options.TrackSourceLocations = true;
				TestResult(env.DoChunk(script, "loader.lua"), true, true, true);
				options.TrackSourceLocations = false;
				TestResult(env.DoChunk(script, "loader.lua"), false, false, false);
			}
			finally
			{
				directory.Delete(true);
			}
		}
	}
}
