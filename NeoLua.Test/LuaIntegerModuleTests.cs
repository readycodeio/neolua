using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaIntegerModuleTests : TestHelper
	{
		[TestMethod]
		[DataRow("dochunk(source)")]
		[DataRow("dochunk('return a, b, 2147483648', 'nested.lua', 'a', 3, 'b', 2)")]
		[DataRow("dochunk(reader, 'nested.lua')")]
		[DataRow("dochunk(compiled)")]
		public void NestedChunksKeepLuaIntegersUntilTheHostReceivesThem(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			const string source = "return 3, 2, 2147483648";
			using var reader = new StringReader(source);
			env["source"] = source;
			env["reader"] = reader;
			env["compiled"] = lua.CompileChunk(source, "nested.lua", null);
			TestResult(env.DoChunk($"local a,b,c = {call} return a/b, a, c", "outer.lua"), 1.5, 3, 2147483648L);
		}

		[TestMethod]
		public void RequireKeepsCachedAndPreloadedIntegers()
			=> TestCode("""
				package.loaded.foo = 3
				package.loaded.bar = 2
				package.preload.first = function() return 3 end
				package.preload.second = function(name) package.loaded[name] = 2 end
				return require("foo") / require("bar"), require("first") / require("second")
				""", 1.5, 1.5);

		[TestMethod]
		public void FileAndModuleResultsKeepLuaIntegers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var name = Guid.NewGuid().ToString("N");
			var file = Path.Combine(Path.GetTempPath(), name + ".lua");
			try
			{
				File.WriteAllText(file, "return 3, 2");
				env["file"] = file;
				env["name"] = name;
				env["dir"] = Path.GetDirectoryName(file);
				env["divisor"] = 2;
				TestResult(env.DoChunk(file), 3, 2);
				TestResult(env.DoChunk("""
					package.path = dir
					local a,b = dofile(file)
					return a/b, require(name)/divisor, require(name)/divisor
					""", "outer.lua"), 1.5, 1.5, 1.5);
			}
			finally
			{
				File.Delete(file);
			}
		}
	}
}
