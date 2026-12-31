using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaIntegerCallTests : TestHelper
	{
		public sealed class Converted(string kind)
		{
			public string Kind { get; } = kind;
			public static implicit operator Converted(int n) => new("int");
			public static implicit operator Converted(long n) => new("long");
		}

		public sealed class Host
		{
			public string Origin { get; set; }
			public Host(int n) => Origin = "int";
			public Host(long n) => Origin = "long";
			public static string Static(int n) => "int";
			public static string Static(long n) => "long";
			public string this[int n] { get => "int"; set => Origin = "int"; }
			public string this[long n] { get => "long"; set => Origin = "long"; }
			public string Pick(int n) => "int";
			public string Pick(long n) => "long";
			public string Pair(int a, long b) => "int,long";
			public string Pair(long a, int b) => "long,int";
			public string Generic<T>(T value) => typeof(T).Name;
			public string Box(object value) => value.GetType().Name;
			public string Pack(params object[] values) => $"{Box(values[0])},{Box(values[1])}";
			public string ConvertedKind(Converted value) => value.Kind;
			public int OnlyInt(int n) => n;
			public int? OptionalInt(int? n) => n;
		}

		private static LuaResult Run(bool typed, string script)
		{
			using var lua = new Lua();
			var host = new Host(0);
			var chunk = lua.CompileChunk(script, "calls.lua", null,
				new("host", typed ? typeof(Host) : typeof(object)),
				new("smallLong", typed ? typeof(long) : typeof(object)),
				new("callback", typed ? typeof(Func<object, string>) : typeof(object)));
			return lua.CreateEnvironment().DoChunk(chunk, host, 1L, new Func<object, string>(host.Box));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void DispatchUsesTheLuaValueAndTheDeclaredClrType(bool typed)
			=> TestResult(Run(typed, """
				return host:Pick(2147483647), host:Pick(2147483648), host:Pick(smallLong),
					host:Pick(1 + 2), host:Pick(2147483647 + 1),
					host:Pair(1, 2147483648), host:Pair(2147483648, 1)
				"""), "int", "long", "long", "int", "long", "int,long", "long,int");

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ClrParametersSeePrimitiveIntegers(bool typed)
			=> TestResult(Run(typed, """
				local function pass(...) return ... end
				return host:Generic(1), host:Generic(2147483648), host:Generic(smallLong),
					host:Box(1), host:Pack(1, 2147483648), callback(1), callback(2147483648),
					host:Pack(pass(2147483648, 1)), host:Box(pass(1))
				"""), "Int32", "Int64", "Int64", "Int32", "Int32,Int64", "Int32", "Int64", "Int64,Int32", "Int32");

		[TestMethod]
		[DataRow("host:Pick(x)")]
		[DataRow("host:ConvertedKind(x)")]
		[DataRow("cast(LuaDLR.Test.LuaIntegerCallTests.Converted, x).Kind")]
		[DataRow("host:Pick(x, 'extra')")]
		[DataRow("pick(host, x)")]
		[DataRow("host:Pick(pass(x))")]
		[DataRow("pick(host, pass(x))")]
		public void OneSiteHandlesBothRangesInEitherOrder(string call)
			=> TestResult(Run(false, $$"""
				local pick = host.Pick
				local function pass(x) return x end
				local function test(x) return {{call}} end
				return test(1), test(2147483648), test(-2147483648), test(-2147483649), test(0)
				"""), "int", "long", "int", "long", "int");

		[TestMethod]
		[DataRow("host:Pick(i)", "int,long,")]
		[DataRow("host:ConvertedKind(i)", "int,long,")]
		[DataRow("host:Generic(i)", "Int32,Int64,")]
		[DataRow("H.Static(i)", "int,long,")]
		[DataRow("H(i).Origin", "int,long,")]
		[DataRow("host[i]", "int,long,")]
		[DataRow("host.Origin", "int,long,")]
		public void TypedCallsFollowLoopVariableAcrossInt32Boundary(string expression, string expected)
			=> TestResult(Run(true, $$"""
				local H <const> = clr.LuaDLR.Test.LuaIntegerCallTests.Host
				local result = ""
				for i=2147483647,2147483648 do
					host[i] = ""
					result = result .. {{expression}} .. ","
				end
				return result
				"""), expected);

		[TestMethod]
		[DataRow("host:Pair(a, b)")]
		[DataRow("host:Pair(b=b, a=a)")]
		[DataRow("host:Pair(pass(a, b))")]
		public void EachArgumentRangeParticipatesInCachedDispatch(string call)
			=> TestResult(Run(false, $$"""
				local function pass(...) return ... end
				local function test(a, b) return {{call}} end
				return test(1, 2147483648), test(2147483648, 1), test(2, 2147483649)
				"""), "int,long", "long,int", "int,long");

		[TestMethod]
		public void PassingThroughLuaPreservesIntegerArithmetic()
			=> TestResult(Run(false, """
				local function twice(x) return x + x end
				local function relay(...) return twice(...) end
				return relay(2147483647), twice(assert(2147483647))
				"""), 4294967294L, 4294967294L);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void NullableIntConversionChecksRange(bool typed)
			=> TestResult(Run(typed, """
				local ok = pcall(function() host:OptionalInt(2147483648) end)
				return ok, host:OptionalInt(2147483647)
				"""), false, int.MaxValue);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void OutOfRangeIntegerFailsAtRuntime(bool typed)
			=> TestResult(Run(typed, """
				local ok = pcall(function() host:OnlyInt(2147483648) end)
				return ok, host:OnlyInt(2147483647)
				"""), false, int.MaxValue);
	}
}
