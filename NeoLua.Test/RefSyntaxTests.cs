using System;
using System.Dynamic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class RefSyntaxTests
	{
		[TestMethod]
		[DataRow("local function f(...) escaped = ... end")]
		[DataRow("local f = setmetatable({}, { __call = function(_, ...) escaped = ... end })")]
		[DataRow("local f = clr.System.Object[]")]
		public void OrdinaryArgumentListsCannotCaptureAReference(string setup)
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk($$"""
				local x = 1
				local escaped
				{{setup}}
				local ok, err = pcall(function() f(ref x) end)
				return ok, type(err), escaped == nil
				""", "escape.lua");
			CollectionAssert.AreEqual(new object[] { false, "string", true }, result.Values);
		}

		public sealed class DynamicReceiver : DynamicObject
		{
			public void Increment(ref int value) => value++;

			public override bool TryInvoke(InvokeBinder binder, object[] args, out object result)
			{
				result = args[0];
				return true;
			}

			public override bool TryInvokeMember(InvokeMemberBinder binder, object[] args, out object result)
			{
				result = args[0];
				return true;
			}
		}

		public sealed class CallableTable : LuaTable
		{
			protected override LuaResult OnCall(object[] args) => new LuaResult(args);
		}

		[TestMethod]
		[DataRow("target(ref x)")]
		[DataRow("target:Method(ref x)")]
		[DataRow("callable(ref x)")]
		public void CustomDispatchCannotReceiveReferenceObjects(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["target"] = new DynamicReceiver();
			env["callable"] = new CallableTable();
			var result = env.DoChunk($$"""
				local x = 1
				local ok, err = pcall(function() return {{call}} end)
				return ok, type(err)
				""", "custom.lua");
			CollectionAssert.AreEqual(new object[] { false, "string" }, result.Values);
		}

		[TestMethod]
		public void StandaloneLambdasCanBindRealMethodsOnDynamicReceivers()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<DynamicReceiver, int, int>>(
				"dynamic.lua", "target:Increment(ref x) return x", "target", "x");
			Assert.AreEqual(5, run(new DynamicReceiver(), 4));

			var invalid = lua.CreateLambda<Func<DynamicReceiver, int, object>>(
				"dynamic.lua", "return target(ref x)", "target", "x");
			Assert.ThrowsExactly<LuaRuntimeException>(() => invalid(new DynamicReceiver(), 4));
		}

		[TestMethod]
		[DataRow("3.5", 3)]
		[DataRow("nil", 0)]
		public void CallbackCannotCoerceAnIncompatibleValueIntoAPinnedTypedLocal(string value, int converted)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk($$"""
				local x : int = 1
				local other : int = 1
				local function assign()
					other = {{value}}
					x = {{value}}
				end
				local ok, err = pcall(function() host:Observe(ref x, ref x, assign) end)
				local after, unaffected = x, other
				assign()
				return ok, err, after, unaffected, x
				""", "pin.lua");
			Assert.AreEqual(5, result.Count);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "type-pinned");
			Assert.AreEqual(11, result[2]);
			Assert.AreEqual(converted, result[3]);
			Assert.AreEqual(converted, result[4]);
		}

		[TestMethod]
		public void PinnedAssignmentChecksTheFirstResultOnce()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local x : int = 1
				local calls = 0
				local function rhs()
					calls = calls + 1
					if calls == 1 then return 3.5, 9 end
					return 7, nil
				end
				local function assign() x = rhs() end
				local ok, err = pcall(function() host:Observe(ref x, ref x, assign) end)
				local during = host:Observe(ref x, ref x, assign)
				assign()
				return ok, type(err), during, x, calls
				""", "pin-rhs.lua");
			CollectionAssert.AreEqual(new object[] { false, "string", 7, 7, 3 }, result.Values);
		}

		[TestMethod]
		public void CompatibleVarargAssignmentUsesOnlyItsFirstValueWhilePinned()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local x : int = 1
				local function assign(...) x = ... end
				local during = host:Observe(ref x, ref x, function() assign(8, 3.5) end)
				return during, x
				""", "pin-varargs.lua");
			CollectionAssert.AreEqual(new object[] { 8, 8 }, result.Values);
		}

		public delegate void Change(ref int value);

		public sealed class Host
		{
			public void Increment(ref int value) => value++;
			public int Observe(ref int first, ref int second, Func<LuaResult> callback)
			{
				first += 10;
				callback();
				return second;
			}
			public void Set(out string value) => value = "set";
			public void Replace(ref Exception error) => error = new Exception("replacement");
		}

		[TestMethod]
		public void CatchFilterSeesOriginalExceptionBeforeItsParameterIsCaptured()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local caught, changed
				do
					error("original")
				end (function (ex)
					caught = ex.Message
					host:Replace(ref ex)
					changed = ex.Message
				end)
				return caught, changed
				""", "catch.lua");
			CollectionAssert.AreEqual(new object[] { "original", "replacement" }, result.Values);
		}

		[TestMethod]
		public void TypedChunkParameterCanBePassedToATypedDelegate()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Change, int, int>>(
				"chunk.lua", "change(ref x) return x", "change", "x");
			Assert.AreEqual(5, run((ref int value) => value++, 4));
		}

		[TestMethod]
		public void EachLoopIterationCapturesItsOwnCell()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local readers = {}
				for i = 1, 2 do
					local x = i
					readers[i] = function() return x end
					host:Increment(ref x)
				end
				return readers[1](), readers[2]()
				""", "loop.lua");
			CollectionAssert.AreEqual(new object[] { 2, 3 }, result.Values);
		}

		[TestMethod]
		public void RefIsStillAnIdentifierAndAFunctionName()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local function ref(x) return x + 1 end
				local function call(f, n) return f(n) end
				return call(ref, ref(2))
				""", "identifier.lua");
			CollectionAssert.AreEqual(new object[] { 4 }, result.Values);
		}

		[TestMethod]
		[DataRow("local h = host", "local x = 1")]
		[DataRow("local h : LuaDLR.Test.RefSyntaxTests.Host = host", "local x : int = 1")]
		public void EarlierClosuresReadAndWriteTheSameLocationDuringACall(string receiver, string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk($$"""
				{{receiver}}
				{{declaration}}
				local before = x
				local seen
				local function observe()
					seen = x
					x = x + 2
				end
				x = 5
				local during = h:Observe(ref x, ref x, observe)
				h:Increment(value = ref x)
				return before, seen, during, x
				""", "capture.lua");
			CollectionAssert.AreEqual(new object[] { 1, 15, 17, 18 }, result.Values);
		}

		[TestMethod]
		[DataRow("x")]
		[DataRow("x : int")]
		public void EachParameterGetsFreshStorageCapturedByTheNestedFunction(string parameter)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk($$"""
				local function counter({{parameter}})
					return function() host:Increment(ref x) return x end
				end
				local a, b = counter(2), counter(7)
				return a(), b(), a()
				""", "parameter.lua");
			CollectionAssert.AreEqual(new object[] { 3, 8, 4 }, result.Values);
		}

		[TestMethod]
		public void OutputRebindsOnlyTheInnerLocalAndLaterAssignmentsRemainVisible()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local x = "outside"
				local read, assigned
				do
					local x
					read = function() return x end
					host:Set(ref x)
					assigned = read()
					x = 4
				end
				return x, assigned, read()
				""", "shadow.lua");
			CollectionAssert.AreEqual(new object[] { "outside", "set", 4 }, result.Values);
		}

		[TestMethod]
		public void ConstCannotBeReboundByReference()
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(
				"local x <const> = 1\nhost:Increment(ref x)", "immutable.lua", null));
			Assert.AreEqual(2, error.Line);
			StringAssert.Contains(error.Message, "const");
		}

		[TestMethod]
		public void ScopedViewReferenceFailsBeforeCompilation()
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Func<NativeViewTests.View, LuaResult>>(
				"scope.lua", "return f(ref v)", "v"));
			StringAssert.Contains(error.Message, "view");
		}
	}
}
