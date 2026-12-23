using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaLoadModeTests : TestHelper
	{
		[TestMethod]
		[DataRow("return 3", "b")]
		[DataRow("return 3", "")]
		[DataRow("", "b")]
		[DataRow("invalid syntax", "T")]
		public void TextModeIsCheckedBeforeParsing(string source, string mode)
			=> TestCode($"return load('{source}', 'text', '{mode}')",
				null, $"attempt to load a text chunk (mode is '{mode}')");

		[TestMethod]
		public void ModeEndsAtTheFirstZeroByte()
			=> TestCode(@"return load('return 3', 'text', 'b\0t')",
				null, "attempt to load a text chunk (mode is 'b')");

		[TestMethod]
		public void InvalidModeArgumentPrecedesReading()
			=> TestCode(@"
				local called = false
				local ok, err = pcall(load, function() called = true end, 'input', false)
				return called, ok, err
				", false, false, "bad argument #3 to 'load' (string expected, got boolean)");

		[TestMethod]
		public void TextModesPreserveTheEnvironment()
			=> TestCode(@"
				local env = {value = 7}
				return load('return 1')(), load('return value', 'text', nil, env)(),
					load('return value', 'text', 't', env)(), load('return value', 'text', 'bt', env)(),
					load('return value', 'text', 'xt', env)()
				", 1, 7, 7, 7, 7);

		[TestMethod]
		public void AnEscapeByteAloneSelectsBinaryMode()
			=> TestCode(@"return load('\27', 'input', 't')",
				null, "attempt to load a binary chunk (mode is 't')");

		[TestMethod]
		public void PermittingBinaryDoesNotCompileBytecodeAsText()
			=> TestCode(@"
				local f, err = load('\27Lua', 'input', 'b')
				return f, type(err), string.find(err, 'binary', 1, true) ~= nil
				", null, "string", true);

		[TestMethod]
		[DataRow("'return 3'", "b", "text")]
		[DataRow("3", "b", "text")]
		[DataRow("nil", "b", "text")]
		[DataRow("''", "b", "text")]
		[DataRow(@"'\27'", "t", "binary")]
		public void RejectedReaderIsCalledOnlyOnce(string first, string mode, string kind)
			=> TestCode($@"
				local calls = 0
				local function read()
					calls = calls + 1
					if calls == 1 then return {first} end
					error('unexpected second read')
				end
				local f, err = load(read, 'input', '{mode}')
				return calls, f, err
				", 1, null, $"attempt to load a {kind} chunk (mode is '{mode}')");

		[TestMethod]
		public void FirstReaderErrorPrecedesModeCheck()
			=> TestCode("return load(function() error('reader failed') end, 'input', 'b')",
				null, "reader failed");

		[TestMethod]
		public void InvalidReaderResultPrecedesModeCheck()
			=> TestCode("return load(function() return true end, 'input', 'b')",
				null, "reader function must return a string");

		[TestMethod]
		public void TextReaderRetainsFirstPieceAndStopsAtEmptyString()
			=> TestCode(@"
				local pieces = {'return ', 'value', '', 'invalid syntax'}
				local i = 0
				local f = load(function() i = i + 1 return pieces[i] end, 'input', 't', {value = 4})
				return i, f()
				", 3, 4);

		[TestMethod]
		[DataRow("", "b", "text")]
		[DataRow("return 3", "b", "text")]
		[DataRow("#!/usr/bin/lua\n\u001bLua", "t", "binary")]
		[DataRow("#comment\r\u001bLua", "b", "text")]
		public void LoadFileChecksModeAfterSkippingTheHeader(string source, string mode, string kind)
			=> TestResult(LoadFile(source, $"return loadfile(path, '{mode}')"),
				null, $"attempt to load a {kind} chunk (mode is '{mode}')");

		[TestMethod]
		public void LoadFilePreservesTheEnvironment()
			=> TestResult(LoadFile("#!/usr/bin/lua\nreturn value", "return loadfile(path, 'bt', {value = 5})()"), 5);

		[TestMethod]
		public void MissingFilePrecedesModeCheck()
			=> TestResult(LoadFile(null, @"
				local f, err = loadfile(path, 'b')
				return f, type(err), string.find(err, 'mode is', 1, true) == nil
				"), null, "string", true);

		[TestMethod]
		[DataRow("''")]
		[DataRow(@"path .. '\0tail'")]
		public void InvalidPathReturnsAnOpenErrorBeforeModeCheck(string filename)
			=> TestResult(LoadFile("return 3", $@"
				local ok, f, err = pcall(loadfile, {filename}, 'b')
				return ok, f, type(err), err and string.find(err, 'mode is', 1, true) == nil
				"), true, null, "string", true);

		private static LuaResult LoadFile(string source, string code)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
			env["path"] = path;
			try
			{
				if (source != null)
					File.WriteAllText(path, source, Encoding.UTF8);
				return env.DoChunk(code, "file.lua");
			}
			finally
			{
				if (source != null)
					File.Delete(path);
			}
		}
	}
}
