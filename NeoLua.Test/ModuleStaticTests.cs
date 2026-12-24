using System;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleStaticTests : TestHelper
	{
		public interface IExplicit
		{
			string this[bool key] { get; }
		}

		public sealed class InternalConstructor
		{
			internal InternalConstructor() { }
		}

		public class Subject : IExplicit
		{
			public string Created { get; }
			public Subject(object arg) => Created = "public";
			internal Subject(string arg) => Created = "internal";
			private Subject(int arg) => Created = "private";

			public static string Pick(object arg) => "public";
			internal static string Pick(string arg) => "internal";
			protected internal static string Shared() => "shared";
			private protected static string Restricted() => "restricted";
			protected static string Derived() => "derived";
			private static string Private() => "private";
			internal static int Field;
			public static int Property { get; internal set; }

			string IExplicit.this[bool index] => "explicit";
			public string this[object index] { get => "public"; set => Value = -1; }
			internal string this[string index] => "internal";
			public int this[int index] { get => Value; internal set => Value = value; }
			public int this[int a, int b] { internal get => Value; set => Value = value; }
			public int Value { get; private set; }
		}

		private static readonly Assembly owner = typeof(Subject).Assembly;

		private static LuaGlobal Environment(Lua lua, Assembly module)
		{
			var env = module == null ? lua.CreateEnvironment() : lua.CreateEnvironment(module);
			env["subject"] = new Subject("test");
			env["hidden"] = LuaType.GetType(typeof(ModuleHiddenType));
			return env;
		}

		private static void Run(string code, bool ownerFirst, Action<LuaResult, bool> check)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk(code, "access.lua", null);
			var friend = new AssemblyName("ModuleFriend");
			friend.SetPublicKey(owner.GetName().GetPublicKey());
			var allowed = AssemblyBuilder.DefineDynamicAssembly(friend, AssemblyBuilderAccess.Run);
			var other = typeof(string).Assembly;
			foreach (var module in ownerFirst ? new[] { owner, other, allowed, null, owner } : new[] { null, allowed, other, owner, null })
				check(chunk.Run(Environment(lua, module)), module == owner || module == allowed);
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public void StaticOverloadsAndConstructors(bool typed, bool ownerFirst)
			=> Run($$"""
				local T {{(typed ? "<const>" : "")}} = clr.LuaDLR.Test.ModuleStaticTests.Subject
				local f = T.Pick
				return T.Pick('a'), f('a'), T('a').Created, T:ctor('a').Created, T(1).Created
				""", ownerFirst, (result, allowed) =>
				{
					var expected = allowed ? "internal" : "public";
					TestResult(result, expected, expected, expected, expected, "public");
				});

		[TestMethod]
		public void InternalTypesAndConstructors()
			=> Run("""
				local T <const> = clr.LuaDLR.Test.ModuleStaticTests.InternalConstructor
				local direct = pcall(function() return T() end)
				local dynamic = pcall(function() return hidden() end)
				local internalType = clr.LuaDLR.Test.ModuleHiddenType
				return direct, dynamic, hidden.Value, internalType ~= nil
				""", false, (result, allowed) => TestResult(result, allowed, allowed, allowed ? 5 : null, allowed));

		[TestMethod]
		public void InternalTypeAliasKeepsItsRuntimeVisibility()
			=> Run("""
				local T <const> = clr.LuaDLR.Test.ModuleHiddenType
				local created, result = pcall(function()
					local x : T = T()
					return x:Read()
				end)
				return T ~= nil, created, created and result, T and T.Value
				""", true, (result, allowed) => TestResult(result, allowed, allowed, allowed ? 5 : false, allowed ? 5 : null));

		[TestMethod]
		public void CallbacksRetainConstructorAndIndexerAccess()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local T <const> = clr.LuaDLR.Test.ModuleStaticTests.Subject
				return function() return T.Pick('a'), T('a').Created, subject['a'] end
				""", "callback.lua", null);
			var own = Environment(lua, owner);
			var other = Environment(lua, null);
			other["callback"] = chunk.Run(own)[0];
			own["callback"] = chunk.Run(other)[0];
			var invoke = lua.CompileChunk("return callback()", "invoke.lua", null);
			TestResult(invoke.Run(own), "public", "public", "public");
			TestResult(invoke.Run(other), "internal", "internal", "internal");
			TestResult(invoke.Run(own), "public", "public", "public");
		}

		[TestMethod]
		public void StaticAccessors()
			=> Run("""
				local T = clr.LuaDLR.Test.ModuleStaticTests.Subject
				local field = pcall(function() T.Field = 42 end)
				local property = pcall(function() T.Property = 43 end)
				local shared, value = pcall(function() return T.Shared() end)
				return field, property, T.Field, shared, shared and value, T.Restricted, T.Derived, T.Private
				""", true, (result, allowed) =>
					TestResult(result, allowed, allowed, allowed ? 42 : null, allowed, allowed ? "shared" : false, null, null, null));

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public void Indexers(bool typed, bool ownerFirst)
			=> Run($$"""
				local x {{(typed ? ": LuaDLR.Test.ModuleStaticTests.Subject" : "")}} = subject
				local set = pcall(function() x[0] = 45 end)
				local first = x[0]
				x[1,2] = 46
				local get, last = pcall(function() return x[1,2] end)
				return x['key'], set, first, get, get and last, x.Value, x[true]
				""", ownerFirst, (result, allowed) =>
					TestResult(result, allowed ? "internal" : "public", allowed, allowed ? 45 : 0, allowed, allowed ? 46 : false, 46, "public"));
	}

	internal sealed class ModuleHiddenType
	{
		public static int Value => 5;
		public int Read() => Value;
	}
}
