using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;
using View = LuaDLR.Test.NativeViewTests.View;

namespace LuaDLR.Test
{
	[TestClass]
	public class CallbackInferenceTests
	{
		public sealed class Host
		{
			public int Cell = 4;
			public string Any(Func<int, object> map) => map(5) switch
			{
				LuaResult values => $"{values.Count}:{string.Join(":", values.Values)}",
				null => "nil",
				var value => value.GetType().Name
			};
			public static int StaticMap(Func<int, int> map) => map(4);
			public int Edit(int delta, Func<View, int, int> edit) => edit(new View(ref Cell), delta);
			public int Map(Func<int, int> map) => map(7);
			public void Push(Action<int> push) => push(8);
			public LuaResult Results(Func<int, LuaResult> collect) => collect(5);
			public LuaResult Text(Func<string, LuaResult> collect) => collect("initial");
			public int Choose(Func<object, LuaResult> apply) => (int)apply(11)[0];
			public int Choose(Func<View, int> apply) => -1;
		}

		[TestMethod]
		[DataRow("function(v, n)")]
		[DataRow("function(v, n : int) : int")]
		[DataRow("function(v : LuaDLR.Test.NativeViewTests.View, n : int) : int")]
		public void InlineCallbackReceivesLinkedViewAndCapturedValue(string signature)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("visit", $$"""
				local offset = 1
				return host:Edit(3, {{signature}}
					v.Value = v.Value + n + offset
					return v.Value
				end)
				""", "host");
			var host = new Host();
			Assert.AreEqual(8, run(host));
			Assert.AreEqual(8, host.Cell);
		}

		[TestMethod]
		public void ViewCaptureIsRejectedAtTheCapture()
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Func<Host, int>>("capture", """
				return host:Edit(1, function(v, n)
					local function leak() return v.Value end
					return n
				end)
				""", "host"));
			Assert.AreEqual(2, error.Line);
			StringAssert.Contains(error.Message.ToLowerInvariant(), "view");
		}

		[TestMethod]
		public void ActionAndFunctionHandleOmittedTypesAndCapturedState()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("map", """
				local sum = 0
				host:Push(function(n) sum = sum + n end)
				return host:Map(function(n) return sum + n end)
				""", "host");
			Assert.AreEqual(15, run(new Host()));
		}

		[TestMethod]
		public void ResultDelegateKeepsTrailingNil()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, LuaResult>>("results",
				"return host:Results(function(n) return n, nil end)", "host");
			var result = run(new Host());
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(5, result[0]);
			Assert.IsNull(result[1]);
		}

		[TestMethod]
		public void ContravariantReferenceParameterCanStillChangeType()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, LuaResult>>("text",
				"return host:Text(function(s) s = false; return s end)", "host");
			var result = run(new Host());
			Assert.AreEqual(1, result.Count);
			Assert.AreEqual(false, result[0]);
		}

		[TestMethod]
		public void CompetingDelegateSignaturesKeepOriginalOverloadSelection()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("choose",
				"return host:Choose(function(v) return v end)", "host");
			Assert.AreEqual(11, run(new Host()));
		}

		[TestMethod]
		[DataRow("n = false")]
		[DataRow("local function change() n = false end; change()")]
		[DataRow("local a; n, a = false, 1")]
		public void InferredArgumentCanChangeTypeInsideLua(string change)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, LuaResult>>("change",
				$"return host:Results(function(n) {change}; return n end)", "host");
			var result = run(new Host());
			Assert.AreEqual(1, result.Count);
			Assert.AreEqual(false, result[0]);
		}

		[TestMethod]
		public void VoidDelegateEvaluatesAllReturnExpressions()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("action", """
				local sum = 0
				local function add(n) sum = sum + n end
				host:Push(function(n) return add(n), add(2) end)
				return sum
				""", "host");
			Assert.AreEqual(10, run(new Host()));
		}

		[TestMethod]
		public void ExplicitObjectDoesNotBecomeAView()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("explicit",
				"return host:Edit(0, function(v : object, n : int) : int return n end)", "host");
			Assert.ThrowsExactly<LuaRuntimeException>(() => run(new Host()));
		}

		[TestMethod]
		public void CallbackFactoryInvocationDoesNotInheritTheCallbackSignature()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("factory", """
				return host:Map(function(s)
					return function(n : int) : int return n + #s end
				end("ok"))
				""", "host");
			Assert.AreEqual(9, run(new Host()));
		}

		[TestMethod]
		public void ConstantTypeAliasCanSupplyCallbackContext()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<int>>("static", """
				local H <const> = clr.LuaDLR.Test.CallbackInferenceTests.Host
				return H.StaticMap(function(n) return n + 1 end)
				""");
			Assert.AreEqual(5, run());
		}

		[TestMethod]
		public void InferredViewDisallowsSuspensionAndReleasesGuardOnError()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = new Host();
			var result = env.DoChunk("""
				local host : LuaDLR.Test.CallbackInferenceTests.Host = source
				local co = coroutine.create(function()
					local ok, message = pcall(function()
						host:Edit(1, function(v, n)
							coroutine.yield("unsafe")
							return n
						end)
					end)
					coroutine.yield("after", ok, message)
				end)
				return coroutine.resume(co)
				""", "yield.lua");
			Assert.AreEqual(4, result.Count);
			Assert.AreEqual(true, result[0]);
			Assert.AreEqual("after", result[1]);
			Assert.AreEqual(false, result[2]);
			StringAssert.Contains((string)result[3], "view");
		}

		[TestMethod]
		[DataRow("function(n)")]
		[DataRow("function(n : int) : object")]
		[DataRow("function(n : int)")]
		public void ObjectCallbackReturnsSingleValue(string signature)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, string>>("object",
				$"return host:Any({signature} return n end)", "host");
			Assert.AreEqual("Int32", run(new Host()));
		}

		[TestMethod]
		[DataRow("function(n) return n, nil, n end", "3:5::5")]
		[DataRow("function(n : int) : object return n, nil, n end", "3:5::5")]
		[DataRow("function(n) return nil end", "nil")]
		[DataRow("function(n) return end", "0:")]
		[DataRow("function(n) end", "0:")]
		[DataRow("function(n) local function other() return n, n end return other() end", "2:5:5")]
		[DataRow("function(n) local function other() return n end return other() end", "Int32")]
		public void ObjectCallbackUsesActualResultCount(string function, string expected)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, string>>("object",
				$"return host:Any({function})", "host");
			Assert.AreEqual(expected, run(new Host()));
		}

		[TestMethod]
		[DataRow("host:Map(map = function(n) return n end)")]
		[DataRow("host:Edit(edit = function(v, n) return v.Value + n end, delta = 3)")]
		[DataRow("host:Edit(delta = 3, edit = function(v, n) return v.Value + n end)")]
		[DataRow("host:Edit(3, edit = function(v, n) return v.Value + n end)")]
		public void NamedCallbackUsesItsMatchingParameter(string call)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("named", "return " + call, "host");
			Assert.AreEqual(7, run(new Host()));
		}

		[TestMethod]
		[DataRow("Edit")]
		[DataRow("unknown")]
		public void UnmatchedNameDoesNotIntroduceAViewBinding(string name)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("name", $$"""
				return host:Edit(delta = 3,
					{{name}} = function(v, n) local function get() return v.Value end return n end,
					edit = function(v : LuaDLR.Test.NativeViewTests.View, n : int) : int return n end)
				""", "host");
			Assert.AreEqual(3, run(new Host()));
		}

		public class Base
		{
			public LuaResult Res(Func<int, LuaResult> map) => map(4);
			public string Describe(object value) => "base";
		}

		public sealed class Child : Base
		{
			public string Describe(int value) => "child";
		}

		[TestMethod]
		[DataRow("")]
		[DataRow("local z = nil")]
		public void UnrelatedAssignmentsDoNotChangeOverloadBinding(string statement)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Base, LuaResult>>("dispatch",
				$"return host:Res(function(n) {statement} return host:Describe(n) end)", "host");
			var result = run(new Child());
			Assert.AreEqual(1, result.Count);
			Assert.AreEqual("child", result[0]);
		}
	}
}
