#region -- copyright --
//
// Licensed to the Apache Software Foundation (ASF) under one
// or more contributor license agreements.  See the NOTICE file
// distributed with this work for additional information
// regarding copyright ownership.  The ASF licenses this file
// to you under the Apache License, Version 2.0 (the
// "License"); you may not use this file except in compliance
// with the License.  You may obtain a copy of the License at
// 
//   http://www.apache.org/licenses/LICENSE-2.0
// 
// Unless required by applicable law or agreed to in writing,
// software distributed under the License is distributed on an
// "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY
// KIND, either express or implied.  See the License for the
// specific language governing permissions and limitations
// under the License.
//
#endregion
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.IronLua
{
	#region -- enum LuaThreadStatus ---------------------------------------------------

	/// <summary>Descripes the status of an LuaThread.</summary>
	public enum LuaThreadStatus
	{
		/// <summary>Coroutine is active but not running.</summary>
		Normal,
		/// <summary>Coroutine is running.</summary>
		Running,
		/// <summary>Coroutine currently calls yield.</summary>
		Suspended,
		/// <summary>Coroutine has stopped.</summary>
		Dead
	} // enum LuaThreadStatus

	#endregion

	#region -- class LuaThread --------------------------------------------------------

	/// <summary>Implemention of the coroutine module.</summary>
	public sealed class LuaThread : IAsyncResult, IDisposable
	{
		private const string csNormal = "normal";
		private const string csRunning = "running";
		private const string csSuspended = "suspended";
		private const string csDead = "dead";
		private const string CannotResume = "cannot resume non-suspended coroutine";

		private static List<LuaThread> luaThreads = new List<LuaThread>();

		private readonly object target;
		private readonly bool isMain;

		private LuaThread() => isMain = true;

		// The main thread has a Lua identity, but never starts a CLR task.
		internal static LuaTable CreateLibrary()
		{
			var main = new LuaThread();
			return new LuaTable
			{
				[nameof(create)] = (Func<object, LuaThread>)create,
				[nameof(resume)] = (Func<LuaThread, object[], LuaResult>)resume,
				[nameof(yield)] = (Func<object[], LuaResult>)yield,
				[nameof(status)] = (Func<object, LuaResult>)status,
				[nameof(wrap)] = (Func<object[], Func<object[], LuaResult>>)LuaWrap,
				[nameof(running)] = (Func<LuaResult>)(() => Running(main))
			};
		}
		private readonly object lockResume = new object();
		private LuaResult currentArguments = null;
		private LuaResult currentYield = null;
		private volatile bool completed;
		private (LuaResult Result, Exception Error) terminal;
		private ManualResetEventSlim evYield = null;
		private ManualResetEventSlim evResume = null;
		private Task taskExecute = null;
		private CancellationTokenSource taskCancelExecute = null;

		#region -- Ctor/Dtor ----------------------------------------------------------

		/// <summary>Creates a new lua thread.</summary>
		/// <param name="target">Delegate that should run as a thread.</param>
		public LuaThread(object target)
		{
			this.target = target;
		} // ctor

		/// <summary>Gibt die Daten frei</summary>
		public void Dispose()
		{
			currentArguments = null;
			currentArguments = null;
			if (taskCancelExecute != null)
			{
				if (!taskCancelExecute.IsCancellationRequested)
					taskCancelExecute.Cancel();
				taskCancelExecute.Dispose();
				taskCancelExecute = null;
			}
			if (evYield != null)
			{
				evYield.Dispose();
				evYield = null;
			}
			if (evResume != null)
			{
				evResume.Set();
				evResume.Dispose();
				evResume = null;
			}
		} // proc Dispose

		/// <summary>Creates a coroutine from an delegate.</summary>
		/// <param name="target"></param>
		/// <returns></returns>
		public static LuaThread create(object target)
			=> new LuaThread(target);
		
		#endregion

		#region -- Resume -------------------------------------------------------------

		/// <summary>Starts the execution of the next part of the thread.</summary>
		/// <param name="args">Arguments, that will pass to the function-part</param>
		/// <returns>Returns the <c>LuaThread</c> as an IAsyncResult.</returns>
		public IAsyncResult BeginResume(object[] args)
			=> TryBeginResume(args) ?? throw new InvalidOperationException(CannotResume);

		private IAsyncResult TryBeginResume(object[] args)
		{
			// A coroutine or its child can call back into this same thread
			// while the caller waits in FinishResume. Reject reentry without waiting.
			if (isMain || Monitor.IsEntered(lockResume) || !Monitor.TryEnter(lockResume))
				return null;

			try
			{
				if (completed)
					return this;

				currentArguments = args;
				if (taskExecute == null)
				{
					evYield = new ManualResetEventSlim(false);
					taskCancelExecute = new CancellationTokenSource();
					// Publish the task before yield() can look it up by Task.CurrentId.
					taskExecute = new Task(ExecuteDelegate, taskCancelExecute.Token);
					taskExecute.Start();
				}
				else if (evResume != null)
				{
					evYield.Reset();
					evResume.Set();
				}

				return this;
			}
			catch
			{
				Monitor.Exit(lockResume);
				throw;
			}
		}

		/// <summary></summary>
		/// <param name="ar"></param>
		/// <returns></returns>
		public LuaResult EndResume(IAsyncResult ar)
		{
			var (result, error) = FinishResume(ar);
			return error == null
				? new LuaResult(true, result)
				: new LuaResult(false, error is LuaRuntimeException lua ? lua.ErrorObject : error);
		}

		private (LuaResult Result, Exception Error) FinishResume(IAsyncResult ar)
		{
			if (this != ar)
				throw new LuaRuntimeException(Properties.Resources.rsCoroutineInvalidAR, 2, false);
			if (!Monitor.IsEntered(lockResume))
				throw new LuaRuntimeException(Properties.Resources.rsCoroutineNoBeginResume, 2, false);

			try
			{
				evYield?.Wait();
				if (!completed)
					return (currentYield, null);

				// Only the resume that ran the body receives its return values or error.
				if (terminal == default)
					return (null, new LuaRuntimeException("cannot resume dead coroutine", 1, true));
				var result = terminal;
				terminal = default;
				return result;
			}
			finally
			{
				Monitor.Exit(lockResume);
			}
		} // proc FinishResume

		/// <summary>Executes a part of the thread.</summary>
		/// <param name="args">Arguments, that will pass to the function-part</param>
		/// <returns>Result of the function.</returns>
		public LuaResult resume(object[] args)
			=> TryBeginResume(args) is IAsyncResult ar ? EndResume(ar) : new LuaResult(false, CannotResume);
		
		/// <summary>Executes a part of the thread.</summary>
		/// <param name="co">Thread, that should resume.</param>
		/// <param name="args">Arguments, that will pass to the function-part</param>
		/// <returns>Result of the function.</returns>
		public static LuaResult resume(LuaThread co, object[] args)
			=> co.resume(args);
		
		#endregion

		#region -- yield --------------------------------------------------------------

		/// <summary>Sends a result to the main-thread.</summary>
		/// <param name="args">Result</param>
		/// <returns>New parameter.</returns>
		public static LuaResult yield(object[] args)
		{
			// xpcall handlers execute in CLR exception filters and cannot suspend.
			if (LuaErrorScope.Current != null)
				throw new LuaRuntimeException("attempt to yield across a C-call boundary", 1, true);

			// search for the correct thread
			LuaThread t = null;
			lock (luaThreads)
			{
				if (Task.CurrentId.HasValue)
					t = luaThreads.Find(c => c.taskExecute != null && c.taskExecute.Id == Task.CurrentId.Value);
			}
			if (t == null)
				throw new LuaRuntimeException(Properties.Resources.rsCoroutineWrongThread, 2, false);

			// yield value
			t.currentYield = args;
			// Reset before waking the caller so an immediate resume cannot be lost.
			t.evResume.Reset();
			t.evYield.Set();
			t.evResume.Wait();

			// return the arguments or stop the background thread
			if (t.evResume == null)
				t.taskCancelExecute.Cancel();
			if (t.currentArguments != null)
				return new LuaResult(t.currentArguments);
			else
				return LuaResult.Empty;
		} // func Yield

		#endregion

		#region -- ExecuteDelegate ----------------------------------------------------

		private void ExecuteDelegate()
		{
			evResume = new ManualResetEventSlim(false);

			Task.Yield(); // force background thread

			// add this thread to the thread-pool
			lock (luaThreads)
				luaThreads.Add(this);

			try
			{
				// A return completes the body. Only an explicit yield should suspend it.
				terminal = ((LuaResult)Lua.RtInvoke(target, currentArguments.Values), null);
			}
			catch (Exception ex)
			{
				// RtInvoke uses DynamicInvoke, which wraps exceptions thrown by the delegate.
				var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
				terminal = (null, cause);
			}
			finally
			{
				// remove the thread from the pool
				lock (luaThreads)
					luaThreads.Remove(this);

				taskExecute = null;
				taskCancelExecute.Dispose();
				taskCancelExecute = null;

				// dispose the events
				currentArguments = null;
				currentYield = LuaResult.Empty;
				evResume.Dispose();
				evResume = null;
				completed = true;
				evYield.Set();
			}
		} // proc ExecuteDelegate

		#endregion

		#region -- IAsyncResult members -----------------------------------------------

		object IAsyncResult.AsyncState => this;
		WaitHandle IAsyncResult.AsyncWaitHandle => evYield.WaitHandle;
		bool IAsyncResult.CompletedSynchronously => evYield == null;
		bool IAsyncResult.IsCompleted => evYield == null ? true : evYield.IsSet;

		#endregion

		#region -- running, status, wrap ----------------------------------------------

		/// <summary>Returns the running coroutine and a boolean if it is the main.</summary>
		/// <returns></returns>
		public static LuaResult running() => Running(null);

		private static LuaResult Running(LuaThread main)
		{
			LuaThread t = null;
			lock (luaThreads)
			{
				if (Task.CurrentId.HasValue)
					t = luaThreads.Find(c => c.taskExecute != null && c.taskExecute.Id == Task.CurrentId.Value);
			}

			return t == null
				? new LuaResult(main, true)
				: new LuaResult(t, false);
		} // func running

		/// <summary>Returns the status of the thread.</summary>
		public LuaThreadStatus Status
		{
			get
			{
				if (isMain)
					return (bool)running()[1] ? LuaThreadStatus.Running : LuaThreadStatus.Normal;
				if (completed)
					return LuaThreadStatus.Dead;
				if (taskExecute is Task activeTask && activeTask.Id == Task.CurrentId)
					return LuaThreadStatus.Running;
				else
				{
					/*
					 * "running", if the coroutine is running (that is, it called status); 
					 * "suspended", if the coroutine is suspended in a call to yield, or if it has not started running yet; 
					 * "normal" if the coroutine is active but not running (that is, it has resumed another coroutine); and 
					 * "dead" if the coroutine has finished its body function, or if it has stopped with an error. 
					 */
					if (evYield == null) // is the coroutine active
						return taskExecute == null ? // is the routine started
							LuaThreadStatus.Suspended : // no, suspended
							LuaThreadStatus.Dead; // yes, dead
					else
						return evYield.IsSet ? // atkive coroutine yields a values
							LuaThreadStatus.Suspended : // currently in the yield
							LuaThreadStatus.Normal; // not in the yield, running or waiting?
				}
			}
		} // prop Status

		/// <summary>Returns the status of the thread.</summary>
		/// <param name="co">Thread</param>
		/// <returns>Returns the status.</returns>
		public static LuaResult status(object co)
		{
			if (co is LuaThread luaThread)
			{
				switch (luaThread.Status)
				{
					case LuaThreadStatus.Dead:
						return new LuaResult(csDead);
					case LuaThreadStatus.Normal:
						return new LuaResult(csNormal);
					case LuaThreadStatus.Running:
						return new LuaResult(csRunning);
					case LuaThreadStatus.Suspended:
						return new LuaResult(csSuspended);
					default:
						throw new LuaRuntimeException("thead-status invalid", 2, false);
				}
			}
			else
				throw new LuaRuntimeException(Properties.Resources.rsCoroutineInvalidCO, 2, false);
		} // func running

		private static Func<object[], LuaResult> LuaWrap([LuaArgumentList] object[] args)
		{
			if (args.Length == 0 || args[0] is not (Delegate or ILuaMethod))
			{
				var actual = args.Length == 0 ? "no value" : LuaGlobal.LuaTypeTest(args[0]);
				throw new LuaRuntimeException($"bad argument #1 to 'wrap' (function expected, got {actual})", 1, true);
			}
			return new LuaThread(args[0]).ResumeWrapped;
		}

		/// <summary>Creates a delegate returning the same status and values as resume.</summary>
		public static Func<object[], LuaResult> wrap(Delegate dlg)
			=> new LuaThread(dlg).resume;

		private LuaResult ResumeWrapped([LuaArgumentList] object[] args)
		{
			// Rethrow after releasing the resume lock so pcall can distinguish
			// a host exception from a Lua error carrying that exception as a value.
			var ar = TryBeginResume(args) ?? throw new LuaRuntimeException(CannotResume, 1, true);
			var (result, error) = FinishResume(ar);
			if (error != null)
				ExceptionDispatchInfo.Throw(error);
			return result;
		}

		#endregion
	} // class LuaThread

	#endregion
}
