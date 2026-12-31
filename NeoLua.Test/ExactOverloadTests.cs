using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ExactOverloadTests : TestHelper
	{
		[TestMethod]
		[DataRow("Append : function(clr.System.String, clr.System.Int32)", "Append(System.String, System.Int32)")]
		[DataRow("Append : function(clr.System.Uri)", "Append(System.Uri)")]
		[DataRow("Append : function()", "Append()")]
		[DataRow("Clear : function(clr.System.String)", "Clear(System.String)")]
		[DataRow("Append[clr.System.NoSuchType]", "System.NoSuchType")]
		[DataRow("Append[nil]", "CLR type")]
		[DataRow("Append['String']", "CLR type")]
		public void InvalidSelectionFailsBeforeInvocation(string selector, string detail)
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk($$"""
				local sb = clr.System.Text.StringBuilder()
				return pcall(function() return sb.{{selector}} end)
				""", "selection.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], detail);
		}

		[TestMethod]
		[DataRow("clr.System.NoSuchType")]
		[DataRow("nil")]
		[DataRow("'String'")]
		public void InvalidSelectorTypeIsAParseError(string parameter)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk($$"""
				local sb = clr.System.Text.StringBuilder()
				return sb.Append : function({{parameter}})
				""", "selection.lua", null));
			Assert.AreEqual(2, error.Line);
			Assert.IsTrue(error.Column > "return sb.Append : function(".Length, error.Message);
		}

		[TestMethod]
		public void OverriddenAndSingleParameterlessMethodsAcceptExplicitReceivers()
			=> TestCode("""
				local sb = clr.System.Text.StringBuilder('abc')
				local show = sb.ToString : function()
				local clear = sb.Clear : function()
				local first = show(sb)
				clear(sb)
				return first, show(sb)
				""", "abc", "");

		[TestMethod]
		public void SelectedMethodKeepsItsMetadataWithoutCapturingTheReceiver()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var builder = new System.Text.StringBuilder();
			env["sb"] = builder;
			var result = env.DoChunk("""
				local append = sb.Append : function(clr.System.String)
				append(sb, 'x')
				return append
				""", "selection.lua");
			var method = (LuaMethod)result[0];
			Assert.AreEqual("x", builder.ToString());
			Assert.IsNull(method.Instance);
			Assert.AreEqual(typeof(string), method.Method.GetParameters()[0].ParameterType);
			Assert.IsFalse(method.IsExtension);
		}

		[TestMethod]
		public void StaticSelectionIncludesTheFirstParameter()
			=> TestCode("""
				local pick = clr.LuaDLR.Test.ExactOverloadTests.Pick
				local Number <const> = clr.System.Int32
				return pick('v' : clr.System.String, 1 : Number),
					pick(2 : Number, 'v' : clr.System.String)
				""", "v1", "2v");

		public static string Pick(string text, int n) => text + n;
		public static string Pick(int n, string text) => n + text;

		[TestMethod]
		public void ClosedGenericTypeAndInterfaceDeclarationShareOneImplementation()
			=> TestCode("""
				local list = clr.System.Collections.Generic.List[clr.System.String]()
				local add = list.Add
				add(list, 'x' : clr.System.String)
				return list[0]
				""", "x");

		[TestMethod]
		public void ObjectListSelectsOnlyThePublicAdd()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local list = clr.System.Collections.Generic.List[clr.object]()
				local add = list.Add : function(clr.object)
				add(list, 'x')
				return add, list.Count, list[0]
				""", "list.lua");
			Assert.AreEqual(3, result.Values.Length);
			var method = (LuaMethod)result[0];
			Assert.AreEqual(typeof(System.Collections.Generic.List<object>), method.Method.DeclaringType);
			Assert.AreEqual(typeof(void), method.Method.ReturnType);
			Assert.AreEqual(1, result[1]);
			Assert.AreEqual("x", result[2]);
		}

		[TestMethod]
		public void ExplicitPropertyAccessorsRequireTheInterface()
			=> TestCode("""
				local list = clr.System.Collections.Generic.List[clr.object]()
				local items : System.Collections.IList = list
				local getter = pcall(function() list:get_IsReadOnly() end)
				local property = pcall(function() list:IsFixedSize() end)
				return getter, property, list.IsReadOnly, items.IsReadOnly, items.IsFixedSize
				""", false, false, null, false, false);

		[TestMethod]
		public void ExplicitOnlyMethodsAreAbsentOnConcreteReceivers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local call = pcall(function() host:Choice('x') end)
				local select = pcall(function() return host.Choice(host, 'x' : clr.string) end)
				return call, select, host.Choice
				""", "concrete.lua"), false, false, null);
		}

		[TestMethod]
		public void ExplicitOverloadCannotCompeteWithPublicMethods()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local pick = host.Pick
				local ok = pcall(function() return pick(host, 1 : clr.int) end)
				return host:Pick(1), pick(host, 1), ok
				""", "concrete.lua"), "object", "object", false);
		}

		[TestMethod]
		public void OnlyPublicInterfaceExtensionsParticipateInLookup()
		{
			LuaType.RegisterTypeExtension(typeof(ChoiceExtensions));
			LuaType.RegisterMethodExtension(typeof(ChoiceExtensions).GetMethod("HiddenMethod", BindingFlags.NonPublic | BindingFlags.Static));
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local select = host.PublicChoice : function(clr.string)
				local hidden = pcall(function() host:HiddenChoice('x') end)
				return host:PublicChoice('x'), select(host, 'y'), hidden, host.HiddenChoice, host.HiddenMethod
				""", "extensions.lua"), "firstx", "firsty", false, null, null);
		}

		[TestMethod]
		public void InterfaceReceiversExposeInheritedAndExplicitMethods()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local first : LuaDLR.Test.ExactOverloadTests.IDerived = host
				local second : LuaDLR.Test.ExactOverloadTests.ISecond = host
				local choose = first.Choice
				return first:Choice('x'), choose(first, 'x'), choose(first, 'x' : clr.string), second:Choice('x')
				""", "interface.lua"), "first", "first", "first", "second");
		}

		[TestMethod]
		public void StaticSelectionKeepsTheExactDeclaredSignature()
			=> TestCode("""
				local f = clr.System.Math.Max : function(clr.System.Int32, clr.System.Int32)
				return f(4, 7)
				""", 7);

		[TestMethod]
		public void OneCallSiteCanSelectDifferentSignaturesAndDifferentTargets()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local function invoke(method) return method(host, 'x') end
				local any = host.Pick : function(clr.object)
				local text = host.Pick : function(clr.string)
				local only = host.Single : function(clr.string)
				return invoke(any), invoke(text), invoke(only), host:Optional('x')
				""", "selection.lua"), "object", "string", "single", 0);
		}

		[TestMethod]
		[DataRow("host.Pick : function(clr.int)", "Pick(System.Int32)")]
		[DataRow("host.Optional : function(clr.System.String)", "Optional(System.String)")]
		[DataRow("host.Many : function(clr.System.String)", "Many(System.String)")]
		[DataRow("(cast(LuaDLR.Test.ExactOverloadTests.IBoth, host).Choice : function(clr.System.String))(host, 'x')", "ambiguous")]
		public void MissingAndAmbiguousSignaturesAreRejected(string selection, string detail)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk($"return pcall(function() return {selection} end)", "selection.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], detail);
		}

		[TestMethod]
		public void ArrayTypeMeansDeclaredParamsArray()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local many = host.Many : function(clr.string[])
				return many(host, 'x', 'y')
				""", "selection.lua"), 2);
		}

		public interface IFirst { string Choice(string value); }
		public interface ISecond { string Choice(string value); }

		public interface IDerived : IFirst { }
		public interface IBoth : IDerived, ISecond { }
		public interface IPick { string Pick(int value); }

		public sealed class Host : IBoth, IPick
		{
			public string Pick(object value) => "object";
			public string Pick(string value) => "string";
			public string Single(string value) => "single";
			public int Optional(string value, int count = 0) => count;
			public int Many(params string[] values) => values.Length;
			string IPick.Pick(int value) => "int";
			string IFirst.Choice(string value) => "first";
			string ISecond.Choice(string value) => "second";
		}
	}

	public static class ChoiceExtensions
	{
		public static string PublicChoice(this ExactOverloadTests.IFirst value, string arg) => value.Choice(arg) + arg;
		internal static string HiddenChoice(this ExactOverloadTests.IFirst value, string arg) => value.Choice(arg);
		private static string HiddenMethod(ExactOverloadTests.IFirst value) => value.Choice("");
	}
}
