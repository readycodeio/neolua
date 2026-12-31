using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

[assembly: InternalsVisibleTo("ModuleFriend, PublicKey=0024000004800000940000000602000000240000525341310004000001000100F94D9D7C92E0848EAB4F6EF97934D020C24BBC122B915B00789AF183F3E3084DC4A0811754A5308C803D25CD14DD42EEE792A84295432DD781995FB270BD29AE90B431E8F74D56EA32BC80955AE81A52E5CACF6834DA0AE4F9C805B436F3B562E415326DA8B3A4DF94E67B4E737B269D4277A03FE45A8F54CF8BC889F60848EA")]

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleExtensionTests : TestHelper
	{
		public interface IReceiver { }

		public sealed class Receiver : IReceiver
		{
			internal string Ordinary() => "ordinary";
		}

		public class OtherMethods
		{
			internal static string Named(Receiver target) => "named";
			internal static string Explicit(Receiver target) => "explicit";
			protected static string Protected(Receiver target) => "protected";
			private static string Private(Receiver target) => "private";
		}

		public class Base
		{
			public string Value => "base";
		}

		internal sealed class Derived : Base
		{
			public new string Value => "derived";
		}

		[TestMethod]
		public void VisibleDerivedDeclarationPrecedesBaseMember()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("return receiver.Value", "derived.lua", null);
			var own = Environment(lua, owner);
			var other = Environment(lua, null);
			other["receiver"] = own["receiver"] = new Derived();
			TestResult(chunk.Run(other), "base");
			TestResult(chunk.Run(own), "derived");
			TestResult(chunk.Run(other), "base");
		}

		[TestMethod]
		public void LoadedCodeUsesTheLoaderModuleWithAnExplicitEnvironment()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local f = load('return receiver.Hidden ~= nil', 'nested', 't', alternate)
				return f()
				""", "loader.lua", null);
			var own = Environment(lua, owner);
			var other = Environment(lua, typeof(string).Assembly);
			other["alternate"] = own;
			own["alternate"] = other;
			TestResult(chunk.Run(other), false);
			TestResult(chunk.Run(own), true);
		}

		private static readonly Assembly owner = typeof(Receiver).Assembly;

		[TestInitialize]
		public void RegisterExtensions()
		{
			LuaType.RegisterTypeExtension(typeof(ModuleExtensions));
			LuaType.RegisterTypeExtension(typeof(HiddenExtensions));
			LuaType.RegisterMethodExtension(typeof(Receiver), typeof(OtherMethods), "Named");
			foreach (var name in new[] { "Explicit", "Private", "Protected" })
				LuaType.RegisterMethodExtension(typeof(OtherMethods).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));
		}

		private static LuaGlobal Environment(Lua lua, Assembly module)
		{
			var env = module == null ? lua.CreateEnvironment() : lua.CreateEnvironment(module);
			env["receiver"] = new Receiver();
			return env;
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public void OneChunkBindsPerModule(bool typed, bool ownerFirst)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk($$"""
				local x {{(typed ? ": LuaDLR.Test.ModuleExtensionTests.Receiver" : "")}} = receiver
				local f = x.Choose
				local ok = pcall(function() return f(x, 'a' : clr.string) end)
				return x:Choose('a'), x.Choose(x, 'a'), f(x, 'a'), ok, f(x, 'b' : clr.object)
				""", "choose.lua", null);
			var own = Environment(lua, owner);
			var other = Environment(lua, typeof(string).Assembly);
			foreach (var env in ownerFirst ? new[] { own, other, own } : new[] { other, own, other })
			{
				var expected = env == own ? "string" : "object";
				TestResult(chunk.Run(env), expected, expected, expected, env == own, "object");
			}
		}

		[TestMethod]
		[DataRow("")]
		[DataRow(": LuaDLR.Test.ModuleExtensionTests.IReceiver")]
		[DataRow(": LuaDLR.Test.ModuleExtensionTests.Receiver")]
		public void InterfaceExtensionsFollowModuleAccess(string declaration)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk($$"""
				local x {{declaration}} = receiver
				local direct, a = pcall(function() return x:FromInterface() end)
				local saved, b = pcall(function() local f = x.FromInterface; return f(x) end)
				return direct, direct and a, saved, saved and b
				""", "interface.lua", null);
			TestResult(chunk.Run(Environment(lua, owner)), true, "interface", true, "interface");
			TestResult(chunk.Run(Environment(lua, null)), false, false, false, false);
		}

		[TestMethod]
		public void OneCallbackCanReceiveDifferentOverloadGroups()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("return receiver.Choose", "group.lua", null);
			var own = Environment(lua, owner);
			var other = Environment(lua, null);
			other["a"] = chunk.Run(own)[0];
			other["b"] = chunk.Run(other)[0];
			TestResult(other.DoChunk("""
				local function invoke(f) return f(receiver, 'x') end
				return invoke(a), invoke(b), invoke(a)
				""", "invoke.lua"), "string", "object", "string");
		}

		[TestMethod]
		public void RegistrationAloneNeverMakesAMethodPublic()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local f = receiver.Hidden
				local saved = pcall(function() return f(receiver) end)
				local direct = pcall(function() return receiver:Hidden() end)
				return saved, direct, receiver.Named ~= nil, receiver.Explicit ~= nil,
					receiver.Protected, receiver.Private, receiver.Ordinary ~= nil
				""", "hidden.lua", null);
			TestResult(chunk.Run(Environment(lua, null)), false, false, false, false, null, null, false);
			TestResult(chunk.Run(Environment(lua, owner)), true, true, true, true, null, null, true);
			TestResult(chunk.Run(Environment(lua, typeof(string).Assembly)), false, false, false, false, null, null, false);
		}

		[TestMethod]
		public void FriendMustMatchTheFullPublicKey()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("return receiver.Hidden ~= nil", "friend.lua", null);
			var friend = new AssemblyName("modulefriend");
			friend.SetPublicKey(owner.GetName().GetPublicKey());
			TestResult(chunk.Run(Environment(lua, AssemblyBuilder.DefineDynamicAssembly(friend, AssemblyBuilderAccess.Run))), true);
			var impostor = new AssemblyName("ModuleFriend");
			impostor.SetPublicKey(typeof(string).Assembly.GetName().GetPublicKey());
			TestResult(chunk.Run(Environment(lua, AssemblyBuilder.DefineDynamicAssembly(impostor, AssemblyBuilderAccess.Run))), false);
			TestResult(chunk.Run(Environment(lua, AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ModuleFriend"), AssemblyBuilderAccess.Run))), false);
		}

		[TestMethod]
		public void ClosuresRetainTheOriginalModuleWhenEnvChanges()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				_ENV = alternate
				return function() return receiver.Hidden ~= nil end
				""", "callback.lua", null);
			var own = Environment(lua, owner);
			var other = Environment(lua, typeof(string).Assembly);
			other["alternate"] = own;
			own["alternate"] = other;
			other["callback"] = chunk.Run(own)[0];
			own["callback"] = chunk.Run(other)[0];
			TestResult(other.DoChunk("return callback()", "other.lua"), true);
			TestResult(own.DoChunk("return callback()", "owner.lua"), false);
		}
	}

	public static class ModuleExtensions
	{
		public static string Choose(this ModuleExtensionTests.Receiver receiver, object arg) => "object";
		public static string Choose(this ModuleExtensionTests.Receiver receiver, int arg) => "int";
		internal static string Choose(this ModuleExtensionTests.Receiver receiver, string arg) => "string";
	}

	internal static class HiddenExtensions
	{
		public static string Hidden(this ModuleExtensionTests.Receiver receiver) => "hidden";
		internal static string FromInterface(this ModuleExtensionTests.IReceiver receiver) => "interface";
	}
}
