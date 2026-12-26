using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class WeakTableTests : TestHelper
	{
		[TestMethod]
		public void TemporaryKeyIsReleasedBeforeIteratingACapturedTable()
			=> TestCode("""
				local t=setmetatable({}, {__mode="k"})
				local function check()
				    t[{}]=true
				    collectgarbage()
				    for k in pairs(t) do return false end
				    return true
				end
				return check()
				""", true);

		[TestMethod]
		public void TemporaryValuesAreReleasedBeforeTheNextStatement()
			=> TestCode("""
				local t=setmetatable({}, {__mode="v"})
				t.v={}
				t[1]={}
				collectgarbage()
				return t.v==nil,t[1]==nil
				""", true, true);

		[TestMethod]
		public void ValuesDisappearFromArrayMembersAndSparseHash()
			=> TestCode("""
				local t = setmetatable({}, {__mode='v'})
				local function fill()
				    t[1],t[2],t[500],t[-1],t.a = {}, {}, {}, {}, {}
				    rawset(t, false, {})
				end
				fill()
				collectgarbage('collect')
				return t[1], t[500], t[-1], rawget(t,'a'), rawget(t,false), #t, rawlen(t), next(t)
				""", null, null, null, null, null, 0, 0, null);

		[TestMethod]
		public void WeakKeysDoNotKeepCyclesAlive()
			=> TestCode("""
				local t = setmetatable({}, {__mode='k'})
				local function fill()
				    local a,b = {}, {}
				    t[a],t[b] = {key=b}, {key=a}
				end
				fill()
				collectgarbage('collect')
				return next(t)
				""", new object[] { null });

		[TestMethod]
		public void ReachableKeyKeepsDependentChainAlive()
			=> TestCode("""
				local t, root = setmetatable({}, {__mode='k'}), {}
				local function fill()
				    local a, b = {}, {}
				    t[root], t[a], t[b] = a, b, {x=42}
				end
				fill()
				collectgarbage('collect')
				return t[t[t[root]]].x
				""", 42);

		[TestMethod]
		public void EitherWeakSideCanClearEntryButScalarsAndStringsRemain()
			=> TestCode("""
				local t, root = setmetatable({}, {__mode='vk'}), {}
				local function fill()
				    t[root],t[{}],t[{}] = {}, root, true
				    t[string.rep('x', 64)] = string.rep('y', 64)
				    t[true],t[1],t[0] = false, 1.5, 0
				end
				fill()
				collectgarbage('collect')
				local count = 0
				for k,v in pairs(t) do count = count + 1 end
				return count,t[root],#t[string.rep('x',64)],t[true],t[1],t[0]
				""", 4, null, 64, false, 1.5, 0);

		[TestMethod]
		public void ChangingSharedModeAndRemovingMetatableRebuildsExistingEntries()
			=> TestCode("""
				local mt = {}
				local function fill()
				    local a,b,c = setmetatable({{},x={}},mt), setmetatable({{}},mt), setmetatable({{}},mt)
				    rawset(mt,'__mode','v')
				    setmetatable(b,nil)
				    setmetatable(c,{__mode='k'})
				    return a,b,c
				end
				local a,b,c = fill()
				collectgarbage('collect')
				return a[1],a.x,type(b[1]),type(c[1])
				""", null, null, "table", "table");

		[TestMethod]
		public void CollectedEntriesBehaveAsMissingAndSupportReinsertion()
			=> TestCode("""
				local writes = 0
				local mt = {__mode='v', __index=function() return 7 end,
				    __newindex=function(t,k,v) writes=writes+1 rawset(t,k,v) end}
				local function fill() return setmetatable({{}, a={}, [false]={}},mt) end
				local t=fill()
				collectgarbage('collect')
				local sum=t[1]+t.a+t[false]
				t[1],t.a,t[false] = 2,3,4
				return sum,writes,t[1],t.a,t[false]
				""", 21, 3, 2, 3, 4);

		[TestMethod]
		public void SequenceOperationsNeverExposeWeakHandles()
			=> TestCode("""
				local a,b = {n=1},{n=2}
				local t = setmetatable({a},{__mode='v'})
				table.insert(t,1,b)
				local copy = table.move(t,1,2,1,{})
				local removed = table.remove(t,1)
				table.move(copy,1,2,1,t)
				return removed==b, copy[1]==b, copy[2]==a, t[1]==b, t[2]==a
				""", true, true, true, true, true);

		[TestMethod]
		public void CloningPreservesWeakStorageWithoutExposingHandles()
			=> TestCode("""
				local t,keep = setmetatable({}, {__mode='v'}), {}
				local function fill()
				    t[1],t[2],t.a,t.x = keep,{},keep,{}
				    return clone(t)
				end
				local copy = fill()
				t[1],t.a = nil,nil
				collectgarbage('collect')
				return copy[1]==keep, copy[2], copy.a==keep, copy.x
				""", true, null, true, null);

		[TestMethod]
		public void ModeChangesAndReplacementsPreserveLiveValues()
			=> TestCode("""
				local mt = {__mode='v'}
				local function fill()
				    local t = setmetatable({{}, a={}, [500]={}},mt)
				    t[1],t.a,t[500] = {n=1},{n=2},{n=3}
				    mt.__mode=nil
				    return t
				end
				local t = fill()
				collectgarbage('collect')
				return t[1].n, t.a.n, t[500].n
				""", 1, 2, 3);

		[TestMethod]
		public void WeakModeIsRawShortAndStopsAtNul()
			=> TestCode("""
				local function fill()
				    local mt = setmetatable({}, {__index={__mode='v'}})
				    return setmetatable({{}}, mt),
				           setmetatable({{}}, {__mode='a\0v'}),
				           setmetatable({{}}, {__mode=string.rep('v',41)}),
				           setmetatable({{}}, {__mode='xv'})
				end
				local a,b,c,d=fill()
				collectgarbage('collect')
				return type(a[1]), type(b[1]), type(c[1]), type(d[1])
				""", "table", "table", "table", "nil");

		[TestMethod]
		public void CapturedFunctionsAndThreadsAreCollectible()
			=> TestCode("""
				local t = setmetatable({}, {__mode='kv'})
				local function fill()
				    local a = {}
				    t.f = function() return a end
				    t[function() return a end] = true
				    t.thread = coroutine.create(function() return a end)
				end
				fill()
				collectgarbage('collect')
				return next(t)
				""", new object[] { null });

		[TestMethod]
		public void IndependentKeysAllowResumingNextFromCollectedValue()
			=> TestCode("""
				local t = setmetatable({}, {__mode='v'})
				local function fill() t.a,t.b,t.c = {},{},{} end
				fill()
				local key = next(t)
				collectgarbage('collect')
				return next(t,key)
				""", new object[] { null });

		[TestMethod]
		public void WeakCollectionViewsTrackLiveSlots()
		{
			var keep = new LuaTable();
			var t = CreateWeakTable(keep);
			GC.Collect();
			var dictionary = (IDictionary<object, object>)t;
			Assert.AreEqual(2, dictionary.Count);
			Assert.AreEqual(1, t.ArrayList.Count);
			Assert.AreEqual(1, t.Members.Count);
			CollectionAssert.AreEquivalent(new object[] { 1, "keep" }, dictionary.Keys.ToArray());
			CollectionAssert.AreEqual(new object[] { keep, keep }, dictionary.Values.ToArray());
			Assert.AreSame(keep, t.Members.Single().Value);
			Assert.AreSame(keep, t.ArrayList.Single());
			Assert.IsFalse(t.ContainsMember("gone"));
			Assert.IsFalse(t.ContainsIndex(2));
			GC.KeepAlive(keep);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static LuaTable CreateWeakTable(LuaTable keep)
			=> new LuaTable
			{
				MetaTable = new LuaTable { ["__mode"] = "kv" },
				[1] = keep, [2] = new LuaTable(), ["keep"] = keep, ["gone"] = new LuaTable(), [new LuaTable()] = keep
			};
	}
}
