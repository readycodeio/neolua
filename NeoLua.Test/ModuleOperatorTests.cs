using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleOperatorTests : TestHelper
	{
		internal sealed class Number
		{
			public static implicit operator double(Number x) => 3.0;
		}

		[TestMethod]
		[DataRow("")]
		[DataRow(": LuaDLR.Test.ModuleOperatorTests.Number")]
		public void NumericFallbackUsesOnlyVisibleConversions(string declaration)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk($$"""
				local n {{declaration}} = value
				local minus, a = pcall(function() return -n end)
				local power, b = pcall(function() return n ^ 2 end)
				return minus, minus and a, power, power and b
				""", "numeric.lua", null);
			var own = lua.CreateEnvironment(typeof(Number).Assembly);
			var other = lua.CreateEnvironment();
			own["value"] = other["value"] = new Number();
			TestResult(chunk.Run(other), false, false, false, false);
			TestResult(chunk.Run(own), true, -3.0, true, 9.0);
		}

		internal sealed class Hidden
		{
			public static int operator +(Hidden x, Hidden y) => 3;
			public static int operator -(Hidden x) => 4;
			public static int operator ~(Hidden x) => 5;
		}

		[TestMethod]
		[DataRow("", false)]
		[DataRow("", true)]
		[DataRow(": LuaDLR.Test.ModuleOperatorTests.Hidden", false)]
		[DataRow(": LuaDLR.Test.ModuleOperatorTests.Hidden", true)]
		public void UnaryAndBinaryOperatorsRespectTheDeclaringType(string declaration, bool ownerFirst)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk($$"""
				local x {{declaration}} = value
				local add, a = pcall(function() return x + x end)
				local negate, b = pcall(function() return -x end)
				local invert, c = pcall(function() return ~x end)
				return add, add and a, negate, negate and b, invert, invert and c
				""", "operators.lua", null);
			var own = lua.CreateEnvironment(typeof(Hidden).Assembly);
			var other = lua.CreateEnvironment();
			own["value"] = other["value"] = new Hidden();
			foreach (var env in ownerFirst ? new[] { own, other, own } : new[] { other, own, other })
			{
				if (env == own)
					TestResult(chunk.Run(env), true, 3, true, 4, true, 5);
				else
					TestResult(chunk.Run(env), false, false, false, false, false, false);
			}
		}
	}
}
