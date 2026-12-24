using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaLibs : TestHelper
	{
		[TestMethod]
		public void TestExecute01()
		{
			// A stderr callback makes os.execute run both commands without opening a console.
			var command = OperatingSystem.IsWindows() ? "exit /b 0" : "exit 0";
			TestCode($"return os.execute([[{command}]], nil, function(line) end)", true, "exit", 0);
		}

		[TestMethod]
		public void TestExecute02()
		{
			var command = OperatingSystem.IsWindows() ? "\"cmd.exe\" /c exit /b 0" : "\"/bin/sh\" -c \"exit 0\"";
			TestCode($"return os.execute([[{command}]], nil, function(line) end)", true, "exit", 0);
		}

		[TestMethod]
		public void TestExecute03()
		{
			var psi = LuaLibraryOS.CreateProcessStartInfo(GetEchoCommand() + " 2>&1");
			psi.RedirectStandardOutput = true;
			psi.UseShellExecute = false;
			psi.CreateNoWindow = true;
			using (Process p = Process.Start(psi))
			{
				var lines = p.StandardOutput.ReadToEnd().ReplaceLineEndings("\n");
				p.WaitForExit();
				Assert.AreEqual(0, p.ExitCode);
				Assert.AreEqual(echoOutput + "\nThis text goes to Standard Error", lines.TrimEnd());
			}
		}

		private static string GetEchoCommand()
		{
			if (!OperatingSystem.IsWindows())
				return "(echo 'This text goes to Standard Output'; echo; echo Line; echo 'This text goes to Standard Error' >&2)";

			var batch = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Lua", "Echo.bat"));
			return $"call \"{batch}\"";
		}

		private const string echoOutput = "This text goes to Standard Output\n\nLine";

		[TestMethod]
		public void TestExecute04()
		{
			TestCode(Lines(
				$"do local f <close> = io.popen([[{GetEchoCommand()}]], 'r+')",
				"  local s = '';",
				"  while true do",
				"    local l = f:read();",
				"    if l ~= nil then",
				"      s = s .. '\\n' .. l;",
				"    else",
				"      break;",
				"    end;",
				"  end;",
				"  return s, f:close()",
				"end;"
			), "\n" + echoOutput, true, "exit", 0);
		}

		[TestMethod]
		public void TestExecute05()
		{
			TestCode(Lines(
				$"do local f <close> = io.popen([[{GetEchoCommand()}]], 'r+')",
				"  local s = '';",
				"  for l in f:lines() do",
				"    s = s .. '\\n' .. l;",
				"  end;",
				"  return s, f:close()",
				"end;"
			), "\n" + echoOutput, true, "exit", 0);
		}

		[TestMethod]
		public void TestIoCloseAfterOutputEof()
		{
			// On Unix, close stdout before the shell exits to exercise the EOF race.
			var command = OperatingSystem.IsWindows()
				? "echo hello& exit /b 7"
				: "echo hello; exec 1>&-; sleep 0.2; exit 7";
			TestCode(Lines(
				$"local f = io.popen([[{command}]])",
				"local line = f:read()",
				"local eof = f:read()",
				"return line, eof, io.close(f)"
			), "hello", null, null, "exit", 7);
		}

		[TestMethod]
		public void TestPipeCloseWaitsForInputEof()
		{
			// The shell cannot exit until closing the write pipe signals EOF.
			var command = OperatingSystem.IsWindows() ? "set /p value= & exit /b 23" : "read value; exit 23";
			TestCode($"local f = io.popen([[{command}]], 'w'); return f:close()", null, "exit", 23);
		}

		[TestMethod]
		public void TestExecuteNonzeroExit()
		{
			var command = OperatingSystem.IsWindows() ? "exit /b 23" : "exit 23";
			TestCode($"return os.execute([[{command}]], nil, function(line) end)", null, "exit", 23);
		}

		[TestMethod]
		public void TestRegEx01()
		{
			TestCode(
				Lines(
					"s = [[",
					"(Standard)",
					"(() Double Brackets ())",
					"( Across Lines",
					")",
					"(()  Double Brackets Across Lines",
					"())",
					"(2 in) (A Line)",
					"Before(Inside)After",
					"MissMatch (found))",
					")Not Matched(",
					"MissMatch2 ((found2)",
					"]]",
					"local t = '';",
					"for k in string.gmatch(s,'%b()') do",
					"  print(k)",
					"  t = t .. k .. '\\n'",
					"end",
					"return t"
				),
				String.Join("\n",
					"(Standard)",
					"(() Double Brackets ())",
					"( Across Lines",
					")",
					"(()  Double Brackets Across Lines",
					"())",
					"(2 in)",
					"(A Line)",
					"(Inside)",
					"(found)",
					"(found2)",
					""
				)
			);
		}

		[TestMethod]
		public void TestFind01()
		{
			TestCode("return string.find('fsdfsdF/R/1/EP', '.*/.*/.*/.*')", 1, 14);
		}

		[TestMethod]
		public void TestFind02()
		{
			TestCode("return string.find('fsdfsdF/R/1/EP', '.*/.*/.*/(.*)')", 1, 14, "EP");
		}

		[TestMethod]
		public void TestFind03()
		{
			TestCode("return string.find('fsdfsdF/R/1/EP', '.*/(.*)/.*/(.*)')", 1, 14, "R", "EP");
		}

		[TestMethod]
		public void TestFind04()
		{
			TestCode("return string.find('   abc', '%a+');", 4, 6);
		} // proc TestRuntimeLua13

		[TestMethod]
		public void TestMatch01()
		{
			TestCode("return string.match('(abc=123)', '%(([%s%a%d%-,=%_]*)');", "abc=123");
		} // proc TestRuntimeLua13

		[TestMethod]
		public void TestLoad01()
		{
			TestCode(Lines(
				//"local fn = function(...) local a, b = ...; return a, b; end;",
				"local fn = load('local a, b = ...; return a, b;');",
				"return fn(23,42);"), 
				23, 42
			);
		}

		[TestMethod]
		public void TestRequire01()
		{
			// Lua should find a module by replacing '?' with the module name in the package path.
			Directory.CreateDirectory("lua_module");
			File.WriteAllText(Path.Combine("lua_module", "ReqModule.lua"), "function foo() return 'bar' end");

			TestCode(Lines(
				"package.path = package.path..';./lua_module/?.lua'",
				"require('ReqModule');",
				"return foo();"),
				"bar"
			);
		}

		[TestMethod]
		public void TestRequire02()
		{
			// Lua should find a module by searching for the module in package path directories
			Directory.CreateDirectory("lua_module");
			File.WriteAllText(Path.Combine("lua_module", "ReqModule.lua"), "function foo() return 'bar' end");

			TestCode(Lines(
					"package.path = package.path..';./lua_module'",
					"require('ReqModule');",
					"return foo();"),
				"bar"
			);
		}

		[TestMethod]
		public void TestRequire03()
		{
			// Lua should find a module by replacing '?' with the module name in the environment LUA_PATH.
			Directory.CreateDirectory("lua_module");
			File.WriteAllText(Path.Combine("lua_module", "ReqModule.lua"), "function foo() return 'bar' end");
			Environment.SetEnvironmentVariable("LUA_PATH", "./lua_module/?.lua");
			TestCode(Lines(
			
					"require('ReqModule');",
					"return foo();"),
				"bar"
			);
		}

		[TestMethod]
		[DataRow("%a", "1a", "a")]
		[DataRow("%%", "1%", "%")]
		[DataRow("%_", "1_", "_")]
		[DataRow("%(([%s%a%d%-,=%_]*)", "f(a_1, b=-2)", "a_1, b=-2")]
		public void PatternsMatchText(string pattern, string subject, string expected)
			=> TestResult(subject.match(pattern), expected);

		[TestMethod]
		[DataRow("kt foobar win64 ", "(kt)%s+(foobar[a-zA-Z]*)%s+([%a%d_]+)%s+", 2, "win64")]
		[DataRow("kt foobar win64 LKG_AutoPlayer_Tests:Autoplayer_", "(kt)%s+(foobar[a-zA-Z]*)%s+([%a%d_]+)%s+", 2, "win64")]
		// 
		public void CanMatchRegularExpression(string line, string pattern, int resultIndex, string expected)
		{
			var res = LuaLibraryString.match(line, pattern);
			Assert.AreEqual(expected, res[resultIndex]);
		}
	}
}