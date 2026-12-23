using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class EnglishDiagnosticTests : TestHelper
	{
		[TestMethod]
		[DataRow("de-DE")]
		[DataRow("pl-PL")]
		public void ParserAndRuntimeUseEnglishRegardlessOfUICulture(string culture)
		{
			var previous = CultureInfo.CurrentUICulture;
			try
			{
				CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
				using var lua = new Lua();
				var error = Assert.ThrowsExactly<LuaParseException>(() =>
					lua.CompileChunk("local item : MissingDiagnosticType", "diagnostics.lua", null));
				Assert.AreEqual("Type 'MissingDiagnosticType' not found.", error.Message);

				var env = lua.CreateEnvironment();
				TestResult(env.DoChunk("return pcall(function() local f = nil; f() end)", "diagnostics.lua"),
					false, "Can not call nil value.");
				TestResult(env.DoChunk("return pcall(function() error('Fehler', 0) end)", "diagnostics.lua"),
					false, "Fehler");
				Assert.AreEqual(culture, CultureInfo.CurrentUICulture.Name);
			}
			finally
			{
				CultureInfo.CurrentUICulture = previous;
			}
		}
	}
}
