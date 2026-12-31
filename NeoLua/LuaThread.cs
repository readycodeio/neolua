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

		// Workers run synchronously. Deferred closers also need the identity of
		// their owner while executing on the thread that called coroutine.close.
		[ThreadStatic]
		private static LuaThread current;

		private readonly object target;
		private readonly bool isMain;

		private LuaThread() => isMain = true;

		// The main thread has a Lua identity, but never starts a CLR task.
		internal static LuaTable CreateLibrary()
		{
			var main = new LuaThread();
			return new LuaTable
			{
				["close"] = (Func<object[], LuaResult>)LuaCloseThread,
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

		// The worker runs on a separate thread. Pass the caller on each resume
		// and release it before the worker suspends or completes.
		private LuaChunk resumer;
		internal static LuaChunk Resumer => current?.resumer;
		private LuaResult currentYield = null;
		private volatile bool completed;
		private (LuaResult Result, Exception Error) terminal;
		private ManualResetEventSlim evYield = null;
		private ManualResetEventSlim evResume = null;
		private Task taskExecute = null;
		private volatile bool closing;
		private Exception failure;
		private List<object> pendingClose;
		private Exception legacyCatch;

		#region -- Ctor/Dtor ----------------------------------------------------------

		/// <summary>Creates a new lua thread.</summary>
		/// <param name="target">Delegate that should run as a thread.</param>
		public LuaThread(object target)
		{
			this.target = target;
		} // ctor

		/// <summary>Close a suspended coroutine and release its wait handles.</summary>
		public void Dispose()
		{
			if (isMain)
				return;
			var previous = failure;
			var error = CloseThread(dispose: true);
			if (error != null && error != previous)
				ExceptionDispatchInfo.Throw(error);
		}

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
				{
					evYield ??= new ManualResetEventSlim(true);
					return this;
				}

				currentArguments = args;
				resumer = Lua.DumpScope.Current;
				if (taskExecute == null)
				{
					evYield = new ManualResetEventSlim(false);
					evResume = new ManualResetEventSlim(false);
					// Start on the host's scheduler, but join only this worker on close.
					// Host children may themselves wait for deferred cleanup.
					taskExecute = new Task(ExecuteDelegate, TaskCreationOptions.DenyChildAttach);
					taskExecute.Start();
				}
				else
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

		private (LuaResult Result, Exception Error) FinishResume(IAsyncResult ar, bool wrapped = false)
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
				if (result.Error != null)
				{
					failure = result.Error;
					if (wrapped)
						result.Error = ClosePending();
				}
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

		#region -- close --------------------------------------------------------------

		private static LuaResult LuaCloseThread([LuaArgumentList] object[] args)
		{
			if (args.Length == 0 || args[0] is not LuaThread thread)
			{
				var actual = args.Length == 0 ? "no value" : LuaGlobal.LuaTypeTest(args[0]);
				throw new LuaRuntimeException($"bad argument #1 to 'coroutine.close' (thread expected, got {actual})", 1, true);
			}

			var error = thread.CloseThread();
			return error == null
				? new LuaResult(true)
				: new LuaResult(false, LuaGlobal.ErrorValue(LuaGlobal.Unwrap(error)));
		}

		private Exception CloseThread(bool dispose = false)
		{
			if (this == current || (isMain && current == null))
				throw new LuaRuntimeException("cannot close a running coroutine", 1, true);
			if (isMain || Monitor.IsEntered(lockResume) || !Monitor.TryEnter(lockResume))
				throw new LuaRuntimeException("cannot close a normal coroutine", 1, true);

			try
			{
				if (!completed && taskExecute != null)
				{
					// The resume lock guarantees that the worker is parked in yield.
					closing = true;
					resumer = Lua.DumpScope.Current;
					evResume.Set();
				}
				taskExecute?.GetAwaiter().GetResult();
				taskExecute = null;
				// A CLR or legacy finally may have replaced the close signal.
				failure ??= terminal.Error;
				terminal = default;
				// Lua close does not invalidate the last completed BeginResume.
				if (dispose)
					Interlocked.Exchange(ref evYield, null)?.Dispose();
				evResume?.Dispose();
				evResume = null;
				completed = true;
				return ClosePending();
			}
			finally
			{
				closing = false;
				Monitor.Exit(lockResume);
			}
		}

		// CLR finally blocks must unwind when a coroutine fails, but Lua leaves
		// unprotected resources open until close. Keep the values in unwind order
		// so no failed coroutine needs a parked Task or a live CLR stack.
		internal static bool DeferClose(object value, Exception error)
		{
			var thread = current;
			if (thread == null || thread.completed || error == null)
				return false;
			if (!thread.closing && (LuaErrorScope.IsProtected || thread.legacyCatch == error))
				return false;
			(thread.pendingClose ??= new List<object>()).Add(value);
			return true;
		}

		private Exception ClosePending()
		{
			var error = failure;
			failure = null;
			if (pendingClose == null)
				return error;

			var caller = current;
			current = this;
			closing = true;
			using var scope = new LuaErrorScope(null);
			try
			{
				foreach (var value in pendingClose)
				{
					try
					{
						LuaClose.Close(value, error);
					}
					catch (Exception next)
					{
						error = LuaGlobal.Unwrap(next);
					}
				}
				return error;
			}
			finally
			{
				pendingClose = null;
				closing = false;
				current = caller;
			}
		}

		private sealed class CloseSignal : Exception { }

		// The forced unwind must cross pcall, xpcall and NeoLua's do/catch.
		internal static bool IsClosing => current is { closing: true, completed: false };

		// A legacy do/catch protects only the matching error and only until
		// its handler starts. A rethrow can still leave the coroutine failed.
		internal struct LegacyCatch
		{
			private Exception previous;
			private bool active;

			public bool Accept(Exception error)
			{
				if (IsClosing)
					return false;
				if (current != null)
				{
					active = true;
					previous = current.legacyCatch;
					current.legacyCatch = error;
				}
				return true;
			}

			public void Exit()
			{
				if (active)
				{
					current.legacyCatch = previous;
					active = false;
				}
			}
		}

		#endregion

		#region -- yield --------------------------------------------------------------

		// A CLR coroutine keeps its stack on one thread. Do not flow this state
		// through ExecutionContext to child coroutines running on separate stacks.
		[ThreadStatic]
		private static int activeViewScopes;

		internal static void EnterViewScope() => activeViewScopes++;
		internal static void LeaveViewScope() => activeViewScopes--;

		/// <summary>Sends a result to the main-thread.</summary>
		/// <param name="args">Result</param>
		/// <returns>New parameter.</returns>
		public static LuaResult yield(object[] args)
		{
			// Message handlers, load readers and forced cleanup cannot suspend.
			if (LuaErrorScope.BlocksYield || current?.closing == true)
				throw new LuaRuntimeException("attempt to yield across a C-call boundary", 1, true);

			if (activeViewScopes != 0)
				throw new LuaRuntimeException("cannot yield while a view is in scope", 1, true);

			var t = current;
			if (t == null)
				throw new LuaRuntimeException(Properties.Resources.rsCoroutineWrongThread, 2, false);

			// yield value
			t.currentYield = args;
			// Reset before waking the caller so an immediate resume cannot be lost.
			t.evResume.Reset();
			t.resumer = null;
			t.evYield.Set();
			t.evResume.Wait();

			if (t.closing)
				throw new CloseSignal();
			return t.currentArguments ?? LuaResult.Empty;
		} // func Yield

		#endregion

		#region -- ExecuteDelegate ----------------------------------------------------

		private void ExecuteDelegate()
		{
			current = this;
			try
			{
				terminal = ((LuaResult)Lua.RtInvokeRaw(target, LuaResult.RawValues(currentArguments)), null);
			}
			catch (Exception ex)
			{
				var cause = LuaGlobal.Unwrap(ex);
				if (cause is not CloseSignal)
					terminal = (null, cause);
			}
			finally
			{
				current = null;
				resumer = null;
				legacyCatch = null;
				currentArguments = null;
				currentYield = null;
				completed = true;
				evYield.Set();
			}
		} // proc ExecuteDelegate

		#endregion

		#region -- IAsyncResult members -----------------------------------------------

		object IAsyncResult.AsyncState => this;
		WaitHandle IAsyncResult.AsyncWaitHandle => evYield?.WaitHandle ?? throw new ObjectDisposedException(nameof(LuaThread));
		bool IAsyncResult.CompletedSynchronously => evYield == null;
		bool IAsyncResult.IsCompleted => evYield?.IsSet ?? true;

		#endregion

		#region -- running, status, wrap ----------------------------------------------

		/// <summary>Returns the running coroutine and a boolean if it is the main.</summary>
		/// <returns></returns>
		public static LuaResult running() => Running(null);

		private static LuaResult Running(LuaThread main)
			=> current == null ? new LuaResult(main, true) : new LuaResult(current, false);

		/// <summary>Returns the status of the thread.</summary>
		public LuaThreadStatus Status
		{
			get
			{
				if (isMain)
					return current == null ? LuaThreadStatus.Running : LuaThreadStatus.Normal;
				if (this == current)
					return LuaThreadStatus.Running;
				if (closing)
					return LuaThreadStatus.Normal;
				if (completed)
					return LuaThreadStatus.Dead;
				return evYield?.IsSet == false ? LuaThreadStatus.Normal : LuaThreadStatus.Suspended;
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
			var (result, error) = FinishResume(ar, wrapped: true);
			if (error != null)
				ExceptionDispatchInfo.Throw(error);
			return result;
		}

		#endregion
	} // class LuaThread

	#endregion
}
