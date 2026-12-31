using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	public class SequenceBox<T> { }
	public class DerivedSequenceBox : SequenceBox<int> { }
	public interface ILabel<T> { }
	public class BothLabels : ILabel<int>, ILabel<string> { }

	public static class GenericExtensions
	{
		public static string LabelType<T>(this ILabel<T> label, object tag) => typeof(T).Name;
		public static string ForIntegers<T>(this IEnumerable<int> values, T argument) => typeof(T).Name;
		public static string ItemType<T>(this SequenceBox<T> box) => typeof(T).Name;
		public static string ElementType<T>(this T[] items) => typeof(T).Name;
		public static string ValueTypeName<T>(this T item) => typeof(T).Name;
		public static string NumberType<T>(this IEnumerable<T> items) where T : struct => typeof(T).Name;
		public static string TextKey<T>(this Dictionary<string, T> values) => typeof(T).Name;
		public static string ChooseReceiver<T>(this IEnumerable<T> items) => "sequence";
		public static string ChooseReceiver<T>(this T[] items) => "array";
	}

	[TestClass]
	public class GenericExtensionTests : TestHelper
	{
		[TestInitialize]
		public void RegisterExtensions() => LuaType.RegisterTypeExtension(typeof(GenericExtensions));

		[TestMethod]
		[DataRow("local items = numbers")]
		[DataRow("local items : int[] = numbers")]
		public void ChainedLinqCallsInferReceiverAndSelector(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["numbers"] = new[] { 1, 2, 3 };
			TestResult(env.DoChunk($$"""
				{{declaration}}
				return items:Where(function(n:int):bool return n > 1 end)
					:Select(function(n:int):int return n * 2 end):Sum()
				""", "linq"), 10);
		}

		[TestMethod]
		public void ConstructingAnInterfaceFromLuaPreservesItsRegisteredExtensions()
		{
			var registered = LuaType.GetType(typeof(IEnumerable<int>));
			var constructed = LuaType.GetType("System.Collections.Generic.IEnumerable")
				.MakeGenericLuaType([LuaType.GetType(typeof(int))]);
			Assert.AreSame(registered, constructed);
			Assert.AreSame(registered, LuaType.GetType(typeof(IEnumerable<int>)));
		}

		[TestMethod]
		[DataRow("local items = xs")]
		[DataRow("local items : string[] = xs")]
		public void InferenceIgnoresNil(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["xs"] = new[] { "ab", "cd" };
			var result = env.DoChunk(declaration + "; return items:Append(nil)", "bounds")[0];
			Assert.IsInstanceOfType<IEnumerable<string>>(result);
		}

		[TestMethod]
		public void InferenceDoesNotInventACommonBaseType()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["xs"] = new[] { "ab", "cd" };
			TestResult(env.DoChunk("""
				local ok = pcall(function() return xs:Append(3) end)
				return ok
				""", "bounds"), false);
		}

		[TestMethod]
		public void GenericBaseReceiverSuppliesItsElementType()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["box"] = new DerivedSequenceBox();
			TestResult(env.DoChunk("return box:ItemType()", "base"), "Int32");
		}

		[TestMethod]
		public void ArrayAndUnconstrainedReceiversUseActualTypes()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["numbers"] = new[] { 1, 2 };
			env["list"] = new List<string>();
			TestResult(env.DoChunk("""
				return numbers:ElementType(), numbers:ValueTypeName(), numbers:ChooseReceiver(), list:ChooseReceiver()
				""", "array"), "Int32", "Int32[]", "array", "sequence");
		}

		[TestMethod]
		public void MultipleInterfacesDoNotInferAnArbitraryReceiverType()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["both"] = new BothLabels();
			env["tag"] = 42;
			TestResult(env.DoChunk("""
				local ambiguous = pcall(function() return both:LabelType(tag) end)
				local label : LuaDLR.Test.ILabel[clr.string] = both
				local saved = label.LabelType
				return ambiguous, label:LabelType(tag), saved(label, tag)
				""", "ambiguity"), false, "String", "String");
		}

		[TestMethod]
		public void ArrayReceiverRequiresACSharpReferenceConversion()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["ints"] = new[] { 1 };
			env["uints"] = new[] { 1u };
			TestResult(env.DoChunk("""
				local ok = pcall(function() return uints:ForIntegers("arg") end)
				return ok, ints:ForIntegers("arg")
				""", "array"), false, "String");
		}

		[TestMethod]
		public void RejectIncompatibleClosedReceiverAndFailedConstraints()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["numbers"] = new List<int>();
			env["names"] = new List<string>();
			env["text"] = new Dictionary<string, int>();
			env["invalid"] = new Dictionary<int, int>();
			TestResult(env.DoChunk("""
				local badConstraint = pcall(function() return names:NumberType() end)
				local badReceiver = pcall(function() return invalid:TextKey() end)
				return numbers:NumberType(), text:TextKey(), badConstraint, badReceiver
				""", "constraints"), "Int32", "Int32", false, false);
		}
	}
}
