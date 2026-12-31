using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ExplicitGenericMethodTests : TestHelper
	{
		public sealed class Host(string id)
		{
			public string Label<T>() => id + typeof(T).Name;
			public string Other<T>() => "other" + typeof(T).Name;
			public string Read<T, U>(string x) => id + typeof(T).Name + typeof(U).Name + x;
			public string Read<T, U>(int x) => id + typeof(T).Name + typeof(U).Name + (x * 2);
			public string Read<T>(int x) => "one";
			public string Read(string x) => "ordinary";
			public string Choose<T>(T value) => "T";
			public string Choose<T>(int value) => "int";
			public string Value<T>() where T : struct => typeof(T).Name;
			public string Pick<T>(int value) where T : struct => "value";
			public string Pick<T>(string value) where T : class => "reference";
			public string Collision(int n) => "ordinary";
			public string Collision<T>() => "generic";
		}

		public static string Pair<T, U>() => typeof(T).Name + "/" + typeof(U).Name;

		[TestMethod]
		public void ClosesAStaticMethodWithNoInferableArguments()
			=> TestCode("""
				local f = clr.LuaDLR.Test.ExplicitGenericMethodTests.Pair[clr.int, clr.string]
				return f()
				""", "Int32/String");

		[TestMethod]
		public void RepeatedSingletonSelectionUsesTheCurrentReceiverMethodAndTypes()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["first"] = new Host("A");
			env["next"] = new Host("B");
			env["native"] = typeof(double);
			TestResult(env.DoChunk("""
				local function invoke(method, self, T) return method[T](self) end
				return invoke(first.Label, first, clr.int), invoke(first.Label, next, clr.int),
					invoke(first.Label, first, clr.string), invoke(first.Other, first, clr.string),
					invoke(next.Label, next, native), invoke(next.Label, first, clr.int)
				""", "selection.lua"), "AInt32", "BInt32", "AString", "otherString", "BDouble", "AInt32");
		}

		[TestMethod]
		public void ClosedOverloadsUseTheReceiverAndRankAtInvocation()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["first"] = new Host("A");
			env["next"] = new Host("B");
			TestResult(env.DoChunk("""
				local function invoke(h, T, U, x) return h.Read[T, U](h, x) end
				return invoke(first, clr.int, clr.string, "x"), invoke(next, clr.int, clr.string, 3),
					invoke(first, clr.string, clr.int, 4), invoke(next, clr.int, clr.string, "y")
				""", "selection.lua"), "AInt32Stringx", "BInt32String6", "AStringInt328", "BInt32Stringy");
		}

		[TestMethod]
		public void ReusesTheClosedMethodSetAcrossLookupsAtOneSite()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host("A");
			var result = env.DoChunk("""
				local function close(m) return m[clr.string, clr.int] end
				local m = host.Read
				local a, b = close(m), close(m)
				return a, b, b(host, "x")
				""", "selection.lua");
			var a = (LuaOverloadedMethod)result[0];
			var b = (LuaOverloadedMethod)result[1];
			Assert.AreEqual(2, a.Count);
			Assert.AreSame(a.methods, b.methods);
			Assert.AreEqual("AStringInt32x", result[2]);
		}

		[TestMethod]
		public void ClosedMethodsRetainTheirDeclaredParameterSpecificity()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host("A");
			TestResult(env.DoChunk("return host.Choose[clr.int](host, 10)", "selection.lua"), "int");
		}

		[TestMethod]
		public void ConstraintsAreCheckedPerOverloadAndPerTypeArgument()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host("A");
			TestResult(env.DoChunk("""
				local function close(T) return host.Value[T] end
				local bad, message = pcall(close, clr.string)
				local ok = close(clr.int)(host)
				local again = pcall(close, clr.string)
				return bad, type(message), ok, again, host.Pick[clr.int](host, 3), host.Pick[clr.string](host, "x")
				""", "selection.lua"), false, "string", "Int32", false, "value", "reference");
		}

		[TestMethod]
		public void TypeArgumentsAlwaysChooseGenericMethodsEvenWhenAParameterListMatches()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host("A");
			TestResult(env.DoChunk("""
				local function pick(T) return host.Collision[T] end
				return pick(clr.int)(host), pick(clr.string)(host), pick(clr.int)(host), host.Read[clr.string](host, 1)
				""", "selection.lua"), "generic", "generic", "generic", "one");
		}

		[TestMethod]
		[DataRow("sb.Append[clr.string]")]
		[DataRow("sb.Clear[]")]
		[DataRow("host.Label[clr.int][]")]
		[DataRow("host.Read[clr.int, clr.string][clr.string]")]
		[DataRow("host.Label[clr.int, clr.string]")]
		public void TypeIndexingRejectsNonGenericMethodsAndWrongArity(string selection)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host("A");
			var result = env.DoChunk($$"""
				local sb = clr.System.Text.StringBuilder()
				return pcall(function() return {{selection}} end)
				""", "selection.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "generic");
		}

		[TestMethod]
		public void FailedSelectionIsInvalidatedWhenALateTypeResolves()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var name = "LateType" + Guid.NewGuid().ToString("N");
			var type = LuaType.GetType(name);
			env["host"] = new Host("A");
			env["T"] = type;
			var chunk = lua.CompileChunk("return pcall(function() return host.Label[T](host) end)", "selection.lua", null);
			Assert.AreEqual(false, chunk.Run(env)[0]);
			var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run);
			var resolved = assembly.DefineDynamicModule(name).DefineType(name, TypeAttributes.Public).CreateType();
			Assert.AreEqual(resolved, type.Type);
			TestResult(chunk.Run(env), true, "A" + name);
		}

		[TestMethod]
		public void AClosedExtensionMustAcceptItsReceiver()
		{
			LuaType.RegisterTypeExtension(typeof(ExplicitGenericExtensions));
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = new[] { 1, 2 };
			TestResult(env.DoChunk("""
				local f = source.DescribeExplicit
				local invalid = pcall(function() return f[clr.string] end)
				return invalid, f[clr.int](source)
				""", "selection.lua"), false, "Int32");
		}
	}

	public static class ExplicitGenericExtensions
	{
		public static string DescribeExplicit<T>(this IEnumerable<T> items) => typeof(T).Name;
	}
}
