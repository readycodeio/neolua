using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;
using System;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableFinalizerTests : TestHelper
	{
		[TestMethod]
		public void BothExplicitSpellingsCollectThroughTheOldestGeneration()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			foreach (var code in new[] { "return collectgarbage()", "return collectgarbage('collect')" })
			{
				var chunk = lua.CompileChunk(code, "collect.lua", null);
				var before = GC.CollectionCount(GC.MaxGeneration);
				TestResult(env.DoChunk(chunk), 0);
				Assert.IsTrue(GC.CollectionCount(GC.MaxGeneration) > before);
			}
		}

		[TestMethod]
		public void DefaultCollectionRunsOnce()
			=> TestCode("""
				local n=0
				local function put()
				    local t=setmetatable({x=23}, {__gc=function(v) n=n+v.x end})
				    t.self=t
				end
				put()
				local r=collectgarbage()
				collectgarbage("collect")
				return n,r
				""", 23, 0);

		[TestMethod]
		public void RegistrationRequiresRawHookAtAttachment()
			=> TestCode("""
				local n=0
				local function hit() n=n+1 end
				local function put()
				    local mt=setmetatable({}, {__index={__gc=hit}})
				    local a,b=setmetatable({},mt),setmetatable({},mt)
				    mt.__gc=hit
				    setmetatable(b,mt)
				end
				put()
				collectgarbage()
				return n
				""", 1);

		[TestMethod]
		public void DispatchChecksTheCurrentRawHook()
			=> TestCode("""
				local n=0
				local function put()
				    local function hit() n=n+1 end
				    local mt={__gc=hit}
				    local a=setmetatable({},mt)
				    mt.__gc=function() n=n+10 end
				    local b=setmetatable({}, {__gc=hit})
				    setmetatable(b,setmetatable({}, {__index={__gc=hit}}))
				end
				put()
				collectgarbage("collect")
				return n
				""", 10);

		[TestMethod]
		public void ErrorsDoNotInterruptReverseOrder()
			=> TestCode("""
				local order=""
				local mt={__gc=function(t)
				    order=order..t.name
				    if t.name=="b" then error("ignored") end
				end}
				local function put()
				    local a=setmetatable({name="a"},mt)
				    local b=setmetatable({name="b"},mt)
				    local c=setmetatable({name="c"},mt)
				    setmetatable(a,mt)
				end
				put()
				collectgarbage()
				return order
				""", "cba");

		[TestMethod]
		public void ResurrectedTablesCanBeMarkedAgain()
			=> TestCode("""
				local saved,n=nil,0
				local mt={__gc=function(t) saved=t n=n+1 end}
				local function put()
				    local a=setmetatable({},mt)
				end
				local function mark()
				    setmetatable(saved,mt)
				    saved=nil
				end
				put()
				collectgarbage()
				local first=n
				mark()
				collectgarbage()
				return first,n
				""", 1, 2);

		[TestMethod]
		public void WeakValuesClearBeforeFinalizationButWeakKeysRemainVisibleToTheHook()
			=> TestCode("""
				local k,v=setmetatable({}, {__mode="k"}),setmetatable({}, {__mode="v"})
				local found,cleared=false,false
				local function put()
				    local t=setmetatable({}, {__gc=function(self)
				        found=k[self] and k[self].owner==self
				        cleared=v[1]==nil
				    end})
				    k[t]={owner=t}
				    v[1]=t
				end
				put()
				collectgarbage()
				collectgarbage()
				return found,cleared,next(k)==nil
				""", true, true, true);

		[TestMethod]
		public void FinalizersCannotSuspendTheCollectingCoroutine()
			=> TestCode("""
				local called=false
				local function put()
				    local t=setmetatable({}, {__gc=function()
				        called=true
				        coroutine.yield("suspended")
				    end})
				end
				local co=coroutine.create(function()
				    put()
				    collectgarbage()
				    return "done"
				end)
				local ok,result=coroutine.resume(co)
				return called,ok,result,coroutine.status(co)
				""", true, true, "done", "dead");

		[TestMethod]
		public void WeakValuesReleaseStrongKeysEvenWithoutAnotherRead()
			=> TestCode("""
				local watch=setmetatable({}, {__mode="k"})
				local t=setmetatable({}, {__mode="v"})
				local function put()
				    local key={}
				    watch[key]=true
				    t[key]={}
				end
				put()
				collectgarbage()
				collectgarbage()
				return next(watch)==nil,next(t)==nil
				""", true, true);

		[TestMethod]
		public void ResurrectedTablesObserveSubsequentChangesOfMode()
			=> TestCode("""
				local saved={}
				local mt={__gc=function(v) saved[v.id]=v end}
				local function put()
				    local a=setmetatable({id=1,x={}},mt)
				end
				put()
				collectgarbage()
				mt.__mode="v"
				collectgarbage()
				return saved[1].x==nil
				""", true);

		[TestMethod]
		public void AFinalizerCannotStartAnotherCollection()
			=> TestCode("""
				local result="not called"
				local function put()
				    local t=setmetatable({}, {__gc=function()
				        result=collectgarbage()
				    end})
				end
				put()
				collectgarbage()
				return result==nil
				""", true);

		[TestMethod]
		public void ClosingDuringACollectionAlsoFinalizesLiveTables()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["shutdown"] = new Action(lua.Dispose);
			env.DoChunk("""
				order=""
				live=setmetatable({}, {__gc=function() order=order.."a" end})
				local function put()
				    local b=setmetatable({}, {__gc=function() order=order.."b" shutdown() end})
				end
				put()
				collectgarbage()
				""", "close.lua");
			Assert.AreEqual("ba", env["order"]);
		}

		[TestMethod]
		public void DisposingAnEngineClosesItsLiveTablesInReverseOrder()
		{
			var lua = new Lua();
			var env = lua.CreateEnvironment();
			env.DoChunk("""
				order=""
				local mt={__gc=function(v) order=order..v.name end}
				a=setmetatable({name="a"}, mt)
				b=setmetatable({name="b"}, mt)
				""", "close.lua");
			lua.Dispose();
			Assert.AreEqual("ba", env["order"]);
		}

		[TestMethod]
		public void PendingHooksWaitForTheirOwnLuaThread()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var thread = 0;
			env["record"] = new Action(() => thread = Environment.CurrentManagedThreadId);
			env.DoChunk("local a=setmetatable({}, {__gc=function() record() end})", "make.lua");
			GC.Collect();
			GC.WaitForPendingFinalizers();
			using var other = new Lua();
			other.CreateEnvironment().DoChunk("collectgarbage()", "other.lua");
			Assert.AreEqual(0, thread);
			env.DoChunk("return 1", "next.lua");
			Assert.AreEqual(Environment.CurrentManagedThreadId, thread);
		}
	}
}
