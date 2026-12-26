using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModulePathTests : TestHelper
	{
		private DirectoryInfo directory;
		private string Root => (directory ??= Directory.CreateTempSubdirectory("modules-")).FullName;

		[TestCleanup]
		public void Cleanup() => directory?.Delete(true);

		[TestMethod]
		[DataRow("?.lua", "tester.lua")]
		[DataRow("?.other", "tester.other")]
		[DataRow("", "tester.lua")]
		public void RequireExpandsDotsOnlyInTheFilename(string template, string leaf)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var util = Directory.CreateDirectory(Path.Combine(Root, "util"));
			var file = Path.Combine(util.FullName, leaf);
			File.WriteAllText(file, "return table.pack(...)");
			env.LuaPackage.path = Path.Combine(Root, template);
			env["expanded"] = Path.Combine("util", "tester");
			TestResult(env.DoChunk("""
				local module, data = require('util.tester')
				local cached = table.pack(require('util.tester'))
				return module.n, module[1], module[2], data, cached.n, cached[1] == module,
					package.loaded['util.tester'] == module, package.loaded[expanded]
				""", "require.lua"), 2, "util.tester", file, file, 1, true, true, null);
		}

		[TestMethod]
		public void SearchPathAndRequireShareTheDirectoryShorthand()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var file = Path.Combine(Root, "sample.lua");
			File.WriteAllText(file, "return true");
			env.LuaPackage.path = Root;
			TestResult(env.DoChunk("""
				local path = package.searchpath("sample", package.path)
				local _, resolved = require("sample")
				return path, resolved
				""", "search.lua"), file, file);
		}

		[TestMethod]
		public void RequireUsesTheFirstMatchingTemplateEvenIfALaterFileIsNewer()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var first = Path.Combine(Root, "sample.lua");
			File.WriteAllText(first, "return 'first'");
			File.WriteAllText(Path.Combine(Root, "sample.new.lua"), "return 'second'");
			File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddHours(-1));
			env.LuaPackage.path = Path.Combine(Root, "?.lua") + ";" + Path.Combine(Root, "?.new.lua");
			TestResult(env.DoChunk("return require('sample')", "order.lua"), "first", first);
		}

		[TestMethod]
		public void RequireAcceptsALiteralFilename()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var file = Path.Combine(Root, "fixed.lua");
			File.WriteAllText(file, "return ...");
			env.LuaPackage.path = file;
			TestResult(env.DoChunk("return require('constant')", "literal.lua"), "constant", file);
		}

		[TestMethod]
		public void SearchPathReturnsTheFirstFilenameWithoutLoadingIt()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var util = Directory.CreateDirectory(Path.Combine(Root, "util"));
			var file = Path.Combine(util.FullName, "tester.other");
			File.WriteAllText(file, "error('should not run')");
			File.WriteAllText(Path.Combine(util.FullName, "tester.lua"), "return true");
			env["templates"] = Path.Combine(Root, "?.other") + ";" + Path.Combine(Root, "?.lua");
			TestResult(env.DoChunk("return package.searchpath('util.tester', templates)", "search.lua"), file);
		}

		[TestMethod]
		public void SearchPathReportsEveryAttemptWithLiteralSeparatorsAndRepeatedMarks()
			=> TestCode("return package.searchpath('util%%tester', './?/?;?.txt;last', '%%', '/')",
				null, "no file './util/tester/util/tester'\n\tno file 'util/tester.txt'\n\tno file 'last'");

		[TestMethod]
		public void EmptySeparatorPreservesDots()
			=> TestCode("return package.searchpath('util.tester', '?.other', '', '/')",
				null, "no file 'util.tester.other'");

		[TestMethod]
		public void NilSeparatorUsesDots()
			=> TestCode("return package.searchpath('util.tester', '?.other', nil, '/')",
				null, "no file 'util/tester.other'");

		[TestMethod]
		public void NumericNamesConvertToStrings()
			=> TestCode("return package.searchpath(42, '?.lua')", null, "no file '42.lua'");

		[TestMethod]
		public void MissingPathRaisesAnArgumentError()
			=> TestCode("return pcall(package.searchpath, 'a')",
				false, "bad argument #2 to 'package.searchpath' (string expected, got no value)");
	}
}
