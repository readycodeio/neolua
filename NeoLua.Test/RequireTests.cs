using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class RequireTests : TestHelper
	{
		[TestMethod]
		public void PreloadPassesNameAndDataAndCachesOnlyTheFirstResult()
			=> TestCode("""
				local calls, module = 0, {}
				package.preload['m.test'] = function(...)
					calls = calls + 1
					module.args = table.pack(...)
					return module, 'discard'
				end
				local first = table.pack(require('m.test'))
				local cached = table.pack(require('m.test'))
				return calls, module.args.n, module.args[1], module.args[2],
					first.n, first[1] == module, first[2], cached.n, cached[1] == module,
					rawget(package.loaded, 'm.test') == module
				""", 1, 2, "m.test", ":preload:", 2, true, ":preload:", 1, true, true);

		[TestMethod]
		public void NoResultDefaultsToTrue()
			=> TestCode("""
				package.preload.m = function() end
				local first, data = require('m')
				return first, data, package.loaded.m, require('m')
				""", true, ":preload:", true, true);

		[TestMethod]
		public void NilResultKeepsExplicitValueAndNonNilResultReplacesIt()
			=> TestCode("""
				package.preload.m = function(name)
					package.loaded[name] = 'explicit'
					return nil, 'discard'
				end
				local first = require('m')
				package.loaded.m = nil
				package.preload.m = function(name)
					package.loaded[name] = 'old'
					return 'new'
				end
				local second = require('m')
				return first, second, package.loaded.m
				""", "explicit", "new", "new");

		[TestMethod]
		public void FalseReloadsAndZeroIsCached()
			=> TestCode("""
				local calls = 0
				package.preload.m = function()
					calls = calls + 1
					if calls == 1 then return false end
					return 0
				end
				local first = require('m')
				local stored = package.loaded.m
				local second = require('m')
				local third = require('m')
				return first, stored, second, third, calls
				""", false, false, 0, 0, 2);

		[TestMethod]
		public void FailedLoaderCanBeRetried()
			=> TestCode("""
				local marker = {}
				package.preload.m = function() error(marker) end
				local ok, err = pcall(require, 'm')
				local stored = package.loaded.m
				package.preload.m = function() return 'done' end
				return ok, err == marker, stored, require('m')
				""", false, true, null, "done", ":preload:");

		[TestMethod]
		public void MissingModuleIdentifiesNameAndPreloadEntry()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				package.path = ''
				return pcall(require, 'missing')
				""", "missing.lua");
			Assert.AreEqual(2, result.Values.Length);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "module 'missing' not found");
			StringAssert.Contains((string)result[1], "no field package.preload['missing']");
		}

		[TestMethod]
		public void FailedSearchReportsThePreloadMessageAndAttemptedFile()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				package.path = './not-here/?.lua'
				package.preload.missing = 'no embedded loader'
				return pcall(require, 'missing')
				""", "search.lua");
			Assert.AreEqual(2, result.Values.Length);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "no embedded loader");
			StringAssert.Contains((string)result[1], "no file './not-here/missing.lua'");
		}

		[TestMethod]
		public void EnvironmentsDoNotShareLoadersOrCachedValues()
		{
			using var lua = new Lua();
			var first = lua.CreateEnvironment();
			var second = lua.CreateEnvironment();
			TestResult(first.DoChunk("""
				package.preload.m = function() return 1 end
				return require('m')
				""", "first.lua"), 1, ":preload:");
			TestResult(second.DoChunk("return package.preload.m, package.loaded.m", "second.lua"), null, null);
		}

		[TestMethod]
		public void FileLoaderReceivesAndReturnsTheResolvedPath()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var dir = Directory.CreateTempSubdirectory("modules-");
			var file = Path.Combine(dir.FullName, "sample.lua");
			try
			{
				File.WriteAllText(file, "return table.pack(...)");
				env.LuaPackage.path = Path.Combine(dir.FullName, "?.lua");
				TestResult(env.DoChunk("""
					local module, data = require('sample')
					return module.n, module[1], module[2], data, require('sample') == module
					""", "file.lua"), 2, "sample", file, file, true);
				TestResult(env.DoChunk("""
					package.loaded.sample = nil
					package.preload.sample = function() return 'preferred' end
					return require('sample')
					""", "priority.lua"), "preferred", ":preload:");
			}
			finally
			{
				File.Delete(file);
				dir.Delete();
			}
		}

		[TestMethod]
		public void NumericNamesUseTheSameStringKeyAsTheLoader()
			=> TestCode("""
				package.preload['42'] = function(name) return name end
				local result = require(42)
				return result, require('42')
				""", "42", "42");

		[TestMethod]
		public void BooleansAreNotModuleNames()
			=> TestCode("return pcall(require, true)", false, "bad argument #1 to 'require' (string expected, got boolean)");
	}
}
