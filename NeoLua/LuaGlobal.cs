using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace Neo.IronLua
{
	#region -- class LuaGlobalPortable ------------------------------------------------

	/// <summary>Basic implementation of all lua packages and functions, that 
	/// are compatible with the portable library.</summary>
	public class LuaGlobal : LuaTable
	{
		/// <summary></summary>
		public const string VersionString = "NeoLua 5.3";

		private readonly Lua lua;

		#region -- Ctor/Dtor ----------------------------------------------------------

		/// <summary>Create a new environment for the lua script manager/compiler.</summary>
		/// <param name="lua">The lua script compiler.</param>
		public LuaGlobal(Lua lua)
			: this(lua, null) { }

		internal Assembly ModuleAssembly { get; }

		internal LuaGlobal(Lua lua, Assembly moduleAssembly)
		{
			ModuleAssembly = moduleAssembly;
			this.lua = lua ?? throw new ArgumentNullException(nameof(lua));
		} // ctor

		/// <summary>Redirects the invoke binder to the script manager/compiler.</summary>
		/// <param name="callInfo"></param>
		/// <returns></returns>
		protected override CallSiteBinder GetInvokeBinder(CallInfo callInfo)
			=> lua.GetInvokeBinder(callInfo);

		#endregion

		// A private LuaMember getter provides the initial field value. Scripts
		// can replace or remove _G without changing the chunk's _ENV binding.
		[LuaMember("_G")]
		private LuaGlobal GlobalTable => this;

		#region -- void RegisterPackage -----------------------------------------------

		/// <summary>Registers a type as an library.</summary>
		/// <param name="name"></param>
		/// <param name="type"></param>
		public void RegisterPackage(string name, Type type)
		{
			if (String.IsNullOrEmpty(name))
				throw new ArgumentNullException(nameof(name));
			if (type == null)
				throw new ArgumentNullException(nameof(type));

			this[name] = LuaType.GetType(type);
		} // func RegisterPackage

		#endregion

		#region -- DoChunk ------------------------------------------------------------

		/// <summary>Compiles and execute the filename.</summary>
		/// <param name="fileName">Name of the lua file.</param>
		/// <param name="args">Parameter definition for the file.</param>
		/// <returns>Return values of the file.</returns>
		public LuaResult DoChunk(string fileName, params KeyValuePair<string, object>[] args)
		{
			using (var sr = new StreamReader(fileName))
				return DoChunk(sr, fileName, args);
		} // proc DoFile

		/// <summary>Compiles and executes code.</summary>
		/// <param name="code">Lua-Code</param>
		/// <param name="name">Name of the lua-code</param>
		/// <param name="args">Parameter definition for the lua-code.</param>
		/// <returns>Return values of the lua-code.</returns>
		public LuaResult DoChunk(string code, string name, params KeyValuePair<string, object>[] args)
		{
			using (var tr = new StringReader(code))
				return DoChunk(tr, name, args);
		} // func DoChunk

		/// <summary>Compiles and execute the stream.</summary>
		/// <param name="tr">Stream</param>
		/// <param name="name">Name of the stream</param>
		/// <param name="args">Parameter definition for the stream.</param>
		/// <returns>Return values of the stream.</returns>
		public LuaResult DoChunk(TextReader tr, string name, params KeyValuePair<string, object>[] args)
		{
			// Prepare the argument values and parameter types.
			object[] callArgs;
			KeyValuePair<string, Type>[] callTypes;
			if (args != null)
			{
				callArgs = new object[args.Length];
				callTypes = new KeyValuePair<string, Type>[args.Length];
				for (var i = 0; i < args.Length; i++)
				{
					callArgs[i] = args[i].Value;
					// DoChunk receives objects. Inferring T here would unbox and copy host storage.
					var type = callArgs[i]?.GetType() ?? typeof(object);
					callTypes[i] = new KeyValuePair<string, Type>(args[i].Key, LuaStruct.IsStruct(type) ? typeof(object) : type);
				}
			}
			else
			{
				callArgs = new object[0];
				callTypes = new KeyValuePair<string, Type>[0];
			}

			// execute block, set compile options
			return DoChunk(lua.CompileChunk(tr, name, DefaultCompileOptions, callTypes), callArgs);
		} // proc DoChunk

		/// <summary>Executes a precompiled chunk on the lua environment.</summary>
		/// <param name="chunk">Compiled chunk.</param>
		/// <param name="callArgs">Arguments for the chunk.</param>
		/// <returns>Return values of the chunk.</returns>
		public LuaResult DoChunk(LuaChunk chunk, params object[] callArgs)
		{
			if (chunk == null)
				throw new ArgumentException(Properties.Resources.rsChunkNotCompiled, nameof(chunk));
			
			return chunk.Run(this, callArgs);
		} // func DoChunk

		/// <summary>Change the default compile options of dochunk or dofile</summary>
		/// <example>DefaultCompileOptions = Lua.StackTraceCompileOptions;</example>
		public LuaCompileOptions DefaultCompileOptions { get; set; } = null;

		#endregion

		#region -- Basic Functions ----------------------------------------------------

		private static bool IsTrue(object value)
		{
			if (value == null)
				return false;
			else if (value is bool l)
				return l;
			else
			{
				try
				{
					return Convert.ToBoolean(value);
				}
				catch
				{
					return true;
				}
			}
		} // func IsTrue

		internal static KeyValuePair<string, object>[] CreateArguments(int offset, object[] args)
		{
			var p = new KeyValuePair<string, object>[(args.Length - offset + 1) / 2]; // on 3 arguments we have 1 parameter

			// create parameter
			for (var i = 0; i < p.Length; i++)
			{
				var j = 2 + i * 2;
				var name = (string)args[j++];
				var value = j < args.Length ? args[j] : null;
				p[i] = new KeyValuePair<string, object>(name, value);
			}

			return p;
		} // func CreateArguments

		/// <summary></summary>
		/// <param name="value"></param>
		/// <param name="message"></param>
		/// <returns></returns>
		[LuaMember("assert")]
		public static object LuaAssert(object value, string message)
		{
			if (!IsTrue(value))
				LuaError(message ?? "assertion failed!", 1);
			return value;
		} // func LuaAssert

		/// <summary></summary>
		/// <param name="opt"></param>
		/// <param name="arg"></param>
		/// <returns></returns>
		public static LuaResult LuaCollectgarbage(string opt = null, object arg = null)
			=> CollectGarbage(Lua.DumpScope.Current?.Lua, opt);

		[LuaMember("collectgarbage")]
		private LuaResult CollectGarbage(string opt = null, object arg = null)
			=> CollectGarbage(lua, opt);

		private static LuaResult CollectGarbage(Lua engine, string opt)
		{
			if (engine?.RunningFinalizers == true)
				return new LuaResult((object)null);
			switch (opt)
			{
				case null:
				case "collect":
					// Only an explicit Lua request triggers a process-wide collection.
					GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
					engine?.AfterCollection();
					return new LuaResult(0);
				case "count":
					var mem = GC.GetTotalMemory(false);
					return new LuaResult(mem / 1024.0, mem % 1024);
				case "isrunning":
				case "step":
					return new LuaResult(true);
				case "setpause":
					return new LuaResult(false);
				default:
					return LuaResult.Empty;
			}
		} // func LuaCollectgarbage

		/// <summary></summary>
		/// <param name="args"></param>
		/// <returns></returns>
		[LuaMember("dofile")]
		private LuaResult LuaDoFile(object[] args)
		{
			if (args == null || args.Length == 0)
				throw new ArgumentException(); // no support for stdin
			else if (args.Length == 1)
				return DoChunk((string)args[0]);
			else
				return DoChunk((string)args[0], CreateArguments(1, args));
		} // func LuaDoFile
		  /// <summary></summary>
		  /// <param name="args"></param>
		  /// <returns></returns>
		[LuaMember("dochunk")]
		private LuaResult LuaDoChunk(object[] args)
		{
			if (args == null || args.Length == 0)
				throw new ArgumentException();

			if (args[0] is LuaChunk chunk)
			{
				if (args.Length == 1)
					return DoChunk(chunk);
				else
				{
					var p = new object[args.Length - 1];
					Array.Copy(args, 1, p, 0, p.Length);
					return DoChunk(chunk, p);
				}
			}
			else if (args[0] is string code)
			{
				if (args.Length == 1)
					return DoChunk(code, "dummy.lua");
				else if (args.Length == 2)
					return DoChunk(code, (string)args[1]);
				else
					return DoChunk(code, (string)args[1], CreateArguments(2, args));
			}
			else if (args[0] is TextReader reader)
			{
				if (args.Length == 1)
					throw new ArgumentOutOfRangeException();
				else if (args.Length == 2)
					return DoChunk(reader, (string)args[1]);
				else
					return DoChunk(reader, (string)args[1], CreateArguments(2, args));
			}
			else
				throw new ArgumentException();
		} // func LuaDoChunk

		#region -- loadfile -----------------------------------------------------------

		#region -- class LuaLoadReturnClosure -----------------------------------------

		internal static LuaSource LoadedSource(Delegate function)
			=> (function.Target as LuaLoadReturnClosure)?.Source;

		private sealed class LuaLoadReturnClosure : ILuaChunkEnvironment
		{
			// Only the environment is a Lua upvalue, even when replaced by debug.setupvalue.
			public LuaTable env;
			private readonly LuaChunk chunk;
			private readonly LuaGlobal loader;

			internal LuaSource Source { get; }

			public LuaLoadReturnClosure(LuaGlobal loader, LuaChunk chunk, LuaTable env, string source)
			{
				this.loader = loader;
				Source = new LuaSource(source);
				this.chunk = chunk;
				this.env = env;
			}

			LuaTable ILuaChunkEnvironment.Environment => env ?? loader;
			Assembly ILuaChunkEnvironment.Module => loader.ModuleAssembly;

			public LuaResult Run(object[] callArgs)
				=> chunk.RunInModule(this, new object[] { callArgs ?? LuaResult.Empty.Values });
		} // class LuaLoadReturnClosure

		#endregion

		private object LuaLoadReturn(LuaChunk c, LuaTable defaultEnv, string source)
		{
			var run = new LuaLoadReturnClosure(this, c, defaultEnv, source);
			return new Func<object[], LuaResult>(run.Run);
		} // func LuaLoadReturn

		private static string LoadMode(object value, string function, int index)
		{
			if (value == null)
				return "bt";
			var mode = ConcatString(value)
				?? throw new LuaRuntimeException($"bad argument #{index} to '{function}' (string expected, got {LuaTypeTest(value)})", 1, true);
			// Lua passes the mode to the parser as a zero-terminated string.
			var end = mode.IndexOf('\0');
			return end < 0 ? mode : mode[..end];
		}

		private LuaResult CheckLoadMode(string mode, int first)
		{
			// Only the first byte selects binary input. EOF is an empty text chunk.
			var binary = first == 0x1b;
			var kind = binary ? "binary" : "text";
			if (!mode.Contains(kind[0]))
				return new LuaResult(null, $"attempt to load a {kind} chunk (mode is '{mode}')");
			return binary && (!Lua.AllowsDump(DefaultCompileOptions) || !Lua.DumpScope.Allows(Lua)) ? new LuaResult(null, "binary chunks are not supported") : null;
		}

		private string ReadLoadPiece(object reader)
		{
			// load catches reader errors locally. Its reader cannot suspend the compiler.
			using var scope = LuaErrorScope.EnterProtectedCall(allowYield: false);
			var value = InvokeDirect(reader, Array.Empty<object>())[0];
			if (value == null)
				return "";
			return ConcatString(value) ?? throw new LuaRuntimeException("reader function must return a string", 1, true);
		}

		[LuaMember("load")]
		private object LuaLoad(object ld, string source, object mode, LuaTable env)
		{
			var allowed = LoadMode(mode, "load", 3);
			if (String.IsNullOrEmpty(source))
				source = "=(load)";

			var text = ConcatString(ld);
			if (text == null && ld is not (ILuaMethod or Delegate))
				throw new LuaRuntimeException($"bad argument #1 to 'load' (function expected, got {LuaTypeTest(ld)})", 1, true);

			try
			{
				var code = text ?? ReadLoadPiece(ld);
				var error = CheckLoadMode(allowed, code.Length == 0 ? -1 : code[0]);
				if (error != null)
					return error;

				var binary = code.Length != 0 && code[0] == 0x1b;
				if (binary && code.Length > Lua.MaxDumpLength)
					return new LuaResult(null, "binary chunk too large");
				if (text == null && code.Length != 0)
				{
					var buffer = new StringBuilder(code);
					string part;
					while ((part = ReadLoadPiece(ld)).Length != 0)
					{
						if (binary && part.Length > Lua.MaxDumpLength - buffer.Length)
							return new LuaResult(null, "binary chunk too large");
						buffer.Append(part);
					}
					code = buffer.ToString();
				}

				if (binary)
					return Lua.LoadDump(code, ModuleAssembly);
				return LuaLoadReturn(Lua.CompileChunk(code, source, DefaultCompileOptions, new KeyValuePair<string, Type>("...", typeof(object[]))), env, source);
			}
			catch (Exception e)
			{
				return new LuaResult(null, ErrorValue(Unwrap(e)));
			}
		} // func LuaLoad

		[LuaMember("loadfile")]
		private object LuaLoadFile(string filename, object mode, LuaTable env)
		{
			var allowed = LoadMode(mode, "loadfile", 2);
			try
			{
				StreamReader file;
				try
				{
					file = new StreamReader(filename);
				}
				catch (ArgumentException e)
				{
					return new LuaResult(null, e.Message);
				}

				using var reader = file;
				// StreamReader skips the BOM. Lua also ignores a leading # line.
				var header = reader.Peek() == '#';
				if (header)
				{
					while (reader.Read() is not (-1 or '\n'))
					{
					}
				}

				var error = CheckLoadMode(allowed, reader.Peek());
				if (error != null)
					return error;

				if (reader.Peek() == 0x1b)
				{
					var buffer = new StringBuilder();
					var block = new char[4096];
					int read;
					while ((read = reader.Read(block)) != 0)
					{
						if (read > Lua.MaxDumpLength - buffer.Length)
							return new LuaResult(null, "binary chunk too large");
						buffer.Append(block, 0, read);
					}
					return Lua.LoadDump(buffer.ToString(), ModuleAssembly);
				}

				using var lexer = LuaLexer.Create(filename, reader, true, currentLine: header ? 2 : 1);
				return LuaLoadReturn(Lua.CompileChunk(lexer, DefaultCompileOptions, new KeyValuePair<string, Type>("...", typeof(object[]))), env, filename);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or LuaParseException)
			{
				return new LuaResult(null, e.Message);
			}
		} // func LuaLoadFile

		#endregion

		#region -- LuaRequire ---------------------------------------------------------

		private LuaTable loadedModules;
		// Seed on first package access. Later writes to globals and package.loaded
		// are independent, just as they are after luaL_openlibs.
		internal LuaTable LoadedModules => loadedModules ??= new LuaTable
		{
			["_G"] = this,
			["coroutine"] = (object)LuaLibraryCoroutine,
			["table"] = (object)LuaLibraryTable,
			["io"] = (object)LuaLibraryIO,
			["os"] = LuaLibraryOS,
			["string"] = (object)LuaLibraryString,
			["utf8"] = LuaUtf8Module,
			["math"] = (object)LuaLibraryMath,
			["debug"] = DebugLibrary,
			["bit32"] = LuaBit32Library
		};

		[LuaMember("require")]
		private LuaResult LuaRequire([LuaArgumentList] params object[] args)
		{
			var name = args.Length == 0 ? null : ConcatString(args[0]);
			if (name == null)
			{
				var actual = args.Length == 0 ? "no value" : LuaTypeTest(args[0]);
				throw new LuaRuntimeException($"bad argument #1 to 'require' (string expected, got {actual})", 1, true);
			}

			var library = (LuaLibraryPackage)LuaPackage;
			var module = library.loaded.GetMemberValueCore(name);
			if (module is not (null or false))
				return new LuaResult(new[] { module });

			if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
				throw new LuaRuntimeException("C stack overflow", 1, true);

			var loader = library.preload.GetMemberValueCore(name);
			string data;
			object result;
			if (loader is Delegate or ILuaMethod)
			{
				data = ":preload:";
				result = InvokeDirect(loader, new object[] { name, data }).Raw(0);
			}
			else
			{
				var chunk = library.FindModuleChunk(this, name, out data, out var missingFiles);
				if (chunk == null)
				{
					var message = loader == null ? $"no field package.preload['{name}']" : ConcatString(loader);
					var detail = message == null ? "" : $"\n\t{message}";
					throw new LuaRuntimeException($"module '{name}' not found:{detail}{missingFiles}", 1, true);
				}

				// The compiled chunk takes one array parameter for Lua's varargs.
				result = chunk.RunInModule(this, new object[] { new object[] { name, data } }).Raw(0);
			}

			// A loader can publish its own value in package.loaded and return nil.
			if (result != null)
				library.loaded[name] = result;
			module = library.loaded.GetMemberValueCore(name);
			if (module == null)
				library.loaded[name] = module = true;
			return new LuaResult(module, data);
		} // func LuaRequire

		#endregion

		/// <summary></summary>
		/// <param name="message"></param>
		/// <param name="level"></param>
		[LuaMember("error")]
		// LuaExceptionDebugger uses this frame for the level of error().
		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void RaiseLuaError(object message, int level)
		{
			// A CLR exception passed as a Lua value is data, distinct from a host throw.
			throw new LuaRuntimeException(message, level == 0 ? 1 : level);
		}

		/// <summary>Raise a Lua error, rethrowing CLR exceptions supplied by the host.</summary>
		public static void LuaError(object message, int level)
		{
			if (message is Exception error)
				throw error;
			RaiseLuaError(message, level);
		} // proc LuaError

		/// <summary>Returns the actual metatable for host code. Lua's getmetatable honors protection markers.</summary>
		public static LuaTable LuaGetMetaTable(object obj)
			=> obj is LuaTable t ? t.MetaTable : null;

		private LuaTable stringMetaTable;

		[LuaMember("getmetatable")]
		private LuaResult LuaGetMetaTableResult([LuaArgumentList] params object[] args)
			=> GetMetaTable(args, false);

		private LuaResult DebugGetMetaTable([LuaArgumentList] params object[] args)
			=> GetMetaTable(args, true);

		private LuaResult GetMetaTable(object[] args, bool debug)
		{
			if (args.Length == 0)
				throw new LuaRuntimeException("bad argument #1 to 'getmetatable' (value expected)", 1, true);

			var meta = args[0] is string
				? stringMetaTable ??= new LuaTable { ["__index"] = (object)LuaLibraryString }
				: LuaGetMetaTable(args[0]);
			var value = debug ? meta : meta?.GetMemberValueCore("__metatable", rawGet: true) ?? meta;
			return new LuaResult(LuaResult.CopyMode.None, new[] { value });
		}

		[LuaMember("clone")]
		private static LuaResult LuaClone([LuaArgumentList] params object[] args)
		{
			if (args.Length == 0)
				throw new LuaRuntimeException("bad argument #1 to 'clone' (value expected)", 1, true);

			var value = args[0];
			if (value is LuaTable table)
				value = table.ShallowClone();
			else if (value is not (null or string or bool) && !LuaEmit.IsLuaNumber(value.GetType()))
			{
				if (!value.GetType().IsValueType)
					throw new LuaRuntimeException($"cannot clone a {LuaTypeTest(value)} value", 1, true);

				// Copy private fields and references without invoking the provider or a constructor.
				value = RuntimeHelpers.GetObjectValue(value);
			}

			return new LuaResult(LuaResult.CopyMode.None, new[] { value });
		}

		/// <summary></summary>
		/// <param name="t"></param>
		/// <returns></returns>
		[LuaMember("rawmembers")]
		public static IEnumerable<KeyValuePair<string, object>> LuaRawMembers(LuaTable t)
		{
			if (t == null)
				throw new ArgumentNullException("#1");

			return t.Members;
		} // func LuaRawMembers

		/// <summary></summary>
		/// <param name="t"></param>
		/// <returns></returns>
		[LuaMember("rawarray")]
		public static IList<object> LuaRawArray(LuaTable t)
		{
			if (t == null)
				throw new ArgumentNullException("#1");

			return t.ArrayList;
		} // func LuaRawArray

		private static LuaResult PairsEnum<TKey>(object s, object current)
		{
			var e = (System.Collections.IEnumerator)s;

			// return value
			if (e.MoveNext())
			{
				var k = (KeyValuePair<TKey, object>)e.Current;
				return new LuaResult(k.Key is int index ? new LuaInteger(index) : (object)k.Key, k.Value);
			}
			else
			{
				var d = e as IDisposable;
				d?.Dispose();
				return LuaResult.Empty;
			}
		} // func pairsEnum

		/// <summary></summary>
		/// <param name="t"></param>
		/// <returns></returns>
		[LuaMember("ipairs")]
		public static LuaResult LuaIPairs(LuaTable t)
		{
			if (t == null)
				throw new ArgumentNullException("#1");

			return new LuaResult(IPairsNext, t, new LuaInteger(0));
		}

		private static readonly Func<LuaTable, object, LuaResult> IPairsNext = (table, control) =>
		{
			var index = unchecked(LuaTable.CheckInteger(control, 2, "ipairs") + 1);
			var value = table.GetSequenceValue(index);
			return value == null ? new LuaResult((object)null)
				: new LuaResult(LuaResult.CopyMode.None, new object[] { new LuaInteger(index), value });
		};

		/// <summary></summary>
		/// <param name="t"></param>
		/// <returns></returns>
		[LuaMember("mpairs")]
		public static LuaResult LuaMPairs(LuaTable t)
		{
			if (t == null)
				throw new ArgumentNullException("#1");

			var e = t.MembersGetEnumerator(forLua: true); // todo: possible memory leak if the enumeration does not reach the end
			return new LuaResult(new Func<object, object, LuaResult>(PairsEnum<string>), e, e);
		} // func LuaPairs

		/// <summary></summary>
		/// <param name="t"></param>
		/// <returns></returns>
		[LuaMember("pairs")]
		public static LuaResult LuaPairs(LuaTable t)
		{
			if (t == null)
				throw new ArgumentNullException("#1");

			var handler = t.MetaTable?.GetMemberValue("__pairs", rawGet: true);
			if (handler == null)
				return new LuaResult(LuaResult.CopyMode.None, new object[] { NextFunction, t, null });

			var result = t.InvokeDirect(handler, new object[] { t });
			return new LuaResult(LuaResult.CopyMode.None, new object[] { result.Raw(0), result.Raw(1), result.Raw(2) });
		} // func LuaPairs

		// Share the actual built-in function with pairs, even if a script rebinds next.
		[LuaMember("next")]
		private static Func<LuaTable, object, LuaResult> NextFunction { get; } = LuaNext;

		private static LuaResult LuaNext(LuaTable t, object next)
		{
			if (t == null)
				throw new LuaRuntimeException("bad argument #1 to 'next' (table expected)", 1, true);
			if (!t.TryNext(next, out var key, out var value))
				throw new LuaRuntimeException("invalid key to 'next'", 1, true);
			return key == null ? new LuaResult((object)null) : new LuaResult(LuaResult.CopyMode.None, new[] { key, value });
		} // func LuaNext

		/// <summary></summary>
		/// <param name="t"></param>
		/// <param name="next"></param>
		/// <returns></returns>
		[LuaMember("nextKey")]
		private static object LuaNextKey(LuaTable t, object next)
			=> t != null && t.TryNext(next, out var key, out _) ? key : null;

		/// <summary></summary>
		[LuaMember("pcall")]
		private LuaResult LuaPCall([LuaArgumentList] params object[] args)
		{
			if (args.Length == 0)
				throw new LuaRuntimeException("bad argument #1 to 'pcall' (value expected)", 1, true);
			return ProtectedCall(args[0], null, args[1..]);
		}

		/// <summary></summary>
		/// <param name="text"></param>
		protected virtual void OnPrint(string text)
		{
			if (Environment.UserInteractive)
				Console.WriteLine(text);
			else
				Debug.WriteLine(text);
		} // proc OnPrint

		/// <summary></summary>
		/// <param name="args"></param>
		[LuaMember("print")]
		private void LuaPrint([LuaArgumentList] params object[] args)
			=> OnPrint(String.Join("\t", args.Select(LuaToString)));

		/// <summary></summary>
		/// <param name="a"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		[LuaMember("rawequal")]
		public static bool LuaRawEqual(object a, object b)
		{
			if (a is null || b is null)
				return a is null && b is null;
			if (a is string text)
				return b is string other && text == other;

			var ta = a.GetType();
			var tb = b.GetType();
			if (ta == tb)
			{
				// Object.Equals treats two NaNs as equal. Lua uses IEEE equality.
				if (a is double d)
					return d == (double)b;
				if (a is float f)
					return f == (float)b;
				if (LuaStruct.IsStruct(ta))
					return ReferenceEquals(a, b) || (LuaStruct.IsSnapshot(a) && LuaStruct.IsSnapshot(b)
						&& Equals(RuntimeHelpers.GetObjectValue(a), RuntimeHelpers.GetObjectValue(b)));
				return ta.IsValueType ? Equals(a, b) : ReferenceEquals(a, b);
			}

			if (!LuaEmit.IsLuaNumber(ta) || !LuaEmit.IsLuaNumber(tb))
				return false;

			// Only numeric storage types can compare equal across different CLR types.
			if (a is float or double)
				(a, b) = (b, a);
			if (b is float or double)
			{
				var number = Convert.ToDouble(b);
				return a switch
				{
					double x => x == number,
					float x => x == number,
					ulong x => LuaEmit.EqualNumbers(x, number),
					_ => LuaEmit.EqualNumbers(Convert.ToInt64(a), number)
				};
			}
			if (a is ulong u)
				return LuaEmit.EqualNumbers(Convert.ToInt64(b), u);
			if (b is ulong v)
				return LuaEmit.EqualNumbers(Convert.ToInt64(a), v);
			return Convert.ToInt64(a) == Convert.ToInt64(b);
		} // func LuaRawEqual

		/// <summary></summary>
		/// <param name="t"></param>
		/// <param name="index"></param>
		/// <returns></returns>
		public static object LuaRawGet(LuaTable t, object index)
			=> t.GetValue(index, true);

		// In the final argument position a missing field contributes one nil, even to varargs.
		[LuaMember("rawget")]
		private static LuaResult LuaRawGetResult(LuaTable t, object index)
			=> new LuaResult(LuaResult.CopyMode.None, new[] { t.GetValueCore(index, true) });

		/// <summary></summary>
		/// <param name="v"></param>
		/// <returns></returns>
		public static int LuaRawLen(object v)
		{
			if (v == null)
				return 0;
			else if (v is LuaTable t)
				return t.Length;
			else
				return Lua.RtLength(v);
		} // func LuaRawLen

		[LuaMember("rawlen")]
		private static LuaInteger LuaRawLength([LuaArgumentList] params object[] args)
		{
			if (args.Length == 0 || args[0] is null)
			{
				var actual = args.Length == 0 ? "no value" : "nil";
				throw new LuaRuntimeException($"bad argument #1 to 'rawlen' (table or string expected, got {actual})", 1, true);
			}
			return new LuaInteger(args[0] is LuaTable table ? table.RawSequenceLength() : LuaRawLen(args[0]));
		}

		/// <summary></summary>
		/// <param name="t"></param>
		/// <param name="index"></param>
		/// <param name="value"></param>
		/// <returns></returns>
		[LuaMember("rawset")]
		public static LuaTable LuaRawSet(LuaTable t, object index, object value)
			=> RawSetValue(t, index, LuaStruct.Export(value));

		// A borrow or view may already have supplied its representation, which
		// must be stored as-is even when the provider returned another snapshot.
		internal static LuaTable RawSetValue(LuaTable t, object index, object value)
		{
			t.SetValue(index, value, true);
			return t;
		} // func RawSetValue

		// A script can alias or replace either built-in. Only the original
		// callable may receive a view that has already supplied its box.
		internal static Delegate TableWriter(object callable, int count)
		{
			var method = callable switch
			{
				LuaMethod m => m.Method,
				Delegate d when d.HasSingleTarget => d.Method,
				_ => null
			};
			if (count == 3 && method == rawSetMethod)
				return (Func<LuaTable, object, object, LuaTable>)RawSetValue;
			return LuaFunctions.InsertWriter(method, count);
		}

		private static readonly MethodInfo rawSetMethod = typeof(LuaGlobal).GetMethod(nameof(LuaRawSet));

		/// <summary></summary>
		/// <param name="index"></param>
		/// <param name="values"></param>
		/// <returns></returns>
		[LuaMember("select")]
		public static LuaResult LuaSelect(string index, [LuaArgumentList] params object[] values)
		{
			if (index == "#")
				return new LuaResult(new LuaInteger(values.Length));
			else
			{
				var idx = Convert.ToInt32(Lua.RtParseNumber(index, true) ?? 0);

				if (idx < 0)
				{
					idx = values.Length + idx;
					if (idx < 0)
						idx = 0;
				}
				else if (idx > 0)
				{
					idx--; // convert 1-based Lua index to 0-based CLR array index
				}
				if (idx < values.Length)
				{
					var r = new object[values.Length - idx];
					Array.Copy(values, idx, r, 0, r.Length);
					return r;
				}
				else
					return LuaResult.Empty;
			}
		} // func LuaSelect

		/// <summary></summary>
		/// <param name="t"></param>
		/// <param name="metaTable"></param>
		/// <returns></returns>
		public static LuaTable LuaSetMetaTable(LuaTable t, LuaTable metaTable)
			=> SetMetaTable(t, metaTable, Lua.DumpScope.Current?.Lua);

		[LuaMember("setmetatable")]
		private LuaTable SetMetaTable(LuaTable t, LuaTable metaTable)
			=> SetMetaTable(t, metaTable, lua);

		private static LuaTable SetMetaTable(LuaTable t, LuaTable metaTable, Lua engine)
		{
			if (t.MetaTableProtection != null)
				throw new LuaRuntimeException("cannot change a protected metatable", 1, true);
			t.SetMetaTable(metaTable, engine);
			return t;
		} // proc LuaSetMetaTable

		/// <summary></summary>
		/// <param name="v"></param>
		/// <param name="iBase"></param>
		/// <returns></returns>
		[LuaMember("tonumber")]
		private object LuaToNumberResult(object v, int? iBase = null)
		{
			// A bare CLR null becomes zero Lua results. Lua tonumber returns one nil
			// on failure and does not treat booleans as numbers.
			var number = v switch
			{
				string text => Lua.RtParseLuaNumber(text, lua.FloatType == LuaFloatType.Double, iBase),
				bool => null,
				_ => LuaToNumber(v, iBase)
			};
			return number ?? new LuaResult((object)null);
		}

		/// <summary>Convert a CLR value to a number, returning null on failure.</summary>
		public object LuaToNumber(object v, int? iBase = null)
		{
			if (v == null)
				return null;
			else
			{
				switch (LuaEmit.GetTypeCode(v.GetType()))
				{
					case LuaEmitTypeCode.String:
						if (iBase.HasValue)
							return Lua.RtParseNumber(null, (string)v, 0, iBase.Value, lua.FloatType == LuaFloatType.Double, false);
						else
							return Lua.RtParseNumber((string)v, lua.FloatType == LuaFloatType.Double, false);
					case LuaEmitTypeCode.SByte:
					case LuaEmitTypeCode.Byte:
					case LuaEmitTypeCode.Int16:
					case LuaEmitTypeCode.UInt16:
					case LuaEmitTypeCode.Int32:
					case LuaEmitTypeCode.UInt32:
					case LuaEmitTypeCode.Int64:
					case LuaEmitTypeCode.UInt64:
					case LuaEmitTypeCode.Single:
					case LuaEmitTypeCode.Double:
					case LuaEmitTypeCode.Decimal:
						return v;
					case LuaEmitTypeCode.Boolean:
						return (bool)v ? 1 : 0;
					default:
						return null;
				}
			}
		} // func LuaToNumber

		[LuaMember("tostring")]
		private static string LuaToStringResult([LuaArgumentList] params object[] args)
			=> args.Length > 0 ? LuaToString(args[0])
				: throw new LuaRuntimeException("bad argument #1 to 'tostring' (value expected)", 1, true);

		/// <summary>Convert a value to its Lua string representation.</summary>
		public static string LuaToString(object v)
		{
			if (v is null)
				return "nil";
			if (v is LuaTable table)
			{
				var meta = table.MetaTable;
				if (meta?.GetMemberValue("__tostring", rawGet: true) is object handler)
				{
					var result = table.InvokeDirect(handler, new object[] { table })[0];
					// lua_isstring accepts numbers, but no other implicit conversions.
					return ConcatString(result)
						?? throw new LuaRuntimeException("'__tostring' must return a string", 1, true);
				}

				var name = meta?.GetMemberValue("__name", rawGet: true) as string ?? "table";
				return $"{name}: {LuaObjectId(table)}";
			}
			if (v is LuaFilePackage or LuaLibraryPackage
				|| v is LuaType { IsNamespace: false } library && IsStaticLibrary(library.Type))
				return $"table: {LuaObjectId(v)}";
			if (v is Delegate or ILuaMethod or LuaThread)
				return $"{LuaTypeTest(v)}: {LuaObjectId(v)}";

			return ConcatString(v) ?? (string)Lua.RtConvertValue(v, typeof(string));
		}

		internal static bool IsStaticLibrary(Type type)
			=> type == typeof(LuaLibraryString) || type == typeof(LuaLibraryMath) || type == typeof(LuaTable)
				|| type == typeof(LuaLibraryOS) || type == typeof(LuaLibraryBit32);

		// Opaque identities survive moving GC without retaining the objects or exposing addresses.
		private static readonly ConditionalWeakTable<object, string> objectIds = new();
		private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, string>> libraryFunctionIds = new();
		private static long nextObjectId;

		private static string NewObjectId(object _)
			=> $"0x{Interlocked.Increment(ref nextObjectId):x}";

		internal static string LuaObjectId(object value)
		{
			// Each lookup wraps the method again. Key by the library owner and function name instead.
			if (value is LuaMethod or LuaOverloadedMethod)
			{
				var method = (ILuaMethod)value;
				if (method.Instance is LuaFilePackage or LuaLibraryPackage || method.Instance == null && IsStaticLibrary(method.Type))
					return libraryFunctionIds.GetOrCreateValue(method.Instance ?? method.Type).GetOrAdd(method.Name, NewObjectId);
			}

			return objectIds.GetValue(value, NewObjectId);
		}

		/// <summary></summary>
		/// <param name="v"></param>
		/// <param name="clr"></param>
		/// <returns></returns>
		[LuaMember("type")]
		public static string LuaTypeTest(object v, bool clr = false)
		{
			if (v == null)
				return "nil";
			else if (v is LuaInteger or int or long or double)
				return "number";
			else if (v is string)
				return "string";
			else if (v is bool)
				return "boolean";
			else if (v is LuaTable)
				return "table";
			else if (v is Delegate || v is ILuaMethod)
				return "function";
			else if (v is LuaThread)
				return "thread";
			else if (v is LuaFile f)
				return f.IsClosed ? "closed file" : "file";
			else
				return clr ? v.GetType().FullName : "userdata";
		} // func LuaType

		[LuaMember("xpcall")]
		private LuaResult LuaXPCall([LuaArgumentList] params object[] args)
		{
			if (args.Length < 2 || args[1] is not (Delegate or ILuaMethod))
			{
				var actual = args.Length < 2 ? "no value" : LuaTypeTest(args[1]);
				throw new LuaRuntimeException($"bad argument #2 to 'xpcall' (function expected, got {actual})", 1, true);
			}
			return ProtectedCall(args[0], args[1], args[2..]);
		}

		// Nested metatable calls can still cross a DynamicInvoke boundary. A
		// TargetInvocationException explicitly thrown by host code is itself the error.
		internal static Exception Unwrap(Exception error)
		{
			while (error is TargetInvocationException { InnerException: { } inner }
				&& error.TargetSite?.DeclaringType?.Assembly == typeof(MethodBase).Assembly)
				error = inner;
			return error;
		}

		internal static object ErrorValue(Exception error)
			=> error switch
			{
				LuaRuntimeException luaError => luaError.ErrorObject,
				DivideByZeroException => "attempt to divide by zero",
				_ => error.Message
			};

		private LuaResult ProtectedCall(object target, object handler, object[] args)
		{
			using var scope = LuaErrorScope.EnterProtectedCall();
			try
			{
				return new LuaResult(true, InvokeDirect(target, args));
			}
			catch (Exception error) when (!LuaThread.IsClosing && handler != null && LuaErrorScope.RecordHandled(error, HandleError(handler, error)))
			{
				return new LuaResult(false, LuaErrorScope.UnwindValue(error));
			}
			catch (Exception error) when (!LuaThread.IsClosing)
			{
				return new LuaResult(false, ErrorValue(Unwrap(error)));
			}
		}

		// The filter runs before the failing stack unwinds. Retry a failing message
		// handler iteratively, so a permanently broken handler cannot overflow the stack.
		private object HandleError(object handler, Exception error)
		{
			for (var attempt = 0; attempt < 32; attempt++)
			{
				try
				{
					error = Unwrap(error);
					using var scope = new LuaErrorScope(error);
					return InvokeDirect(handler, new[] { ErrorValue(error) }).Raw(0);
				}
				catch (Exception next)
				{
					error = next;
				}
			}
			return "error in error handling";
		}

		/// <summary></summary>
		[LuaMember("_VERSION")]
		public virtual string Version { get { return VersionString; } }

		#endregion

		#region -- Basic Libraries ----------------------------------------------------

		private LuaFilePackage io = null;
		private LuaLibraryPackage package = null;

		private LuaTable utf8;

		[LuaMember("utf8")]
		private LuaTable LuaUtf8Module => utf8 ??= LuaLibraryUtf8.CreateLibrary();

		private LuaTable coroutine;

		[LuaMember("coroutine")]
		private LuaTable LuaLibraryCoroutine => coroutine ??= LuaThread.CreateLibrary();

		private LuaTable bit32;

		[LuaMember("bit32")]
		private LuaTable LuaBit32Library => bit32 ??= LuaBit32Module.CreateLibrary();

		private LuaTable debugLibrary;
		private LuaTable DebugLibrary => debugLibrary ??= LuaLibraryDebug.CreateLibrary(DebugGetMetaTable);

		// Defer creating the library until first use. Replacing the global
		// (including setting it to nil) leaves package.loaded.debug intact.
		private bool debugReplaced;
		private object debugValue;
		[LuaMember("debug")]
		internal object LuaDebug
		{
			get => debugReplaced ? debugValue : DebugLibrary;
			set { debugValue = value; debugReplaced = true; }
		}

		[LuaMember("math")]
		private static dynamic LuaLibraryMath => LuaType.GetType(typeof(LuaLibraryMath));

		[LuaMember("string")]
		private static dynamic LuaLibraryString => LuaType.GetType(typeof(LuaLibraryString));

		[LuaMember("table")]
		private static dynamic LuaLibraryTable => LuaType.GetType(typeof(LuaTable));

		/// <summary></summary>
		[LuaMember("io")]
		public dynamic LuaLibraryIO
		{
			get
			{
				if (io == null)
					io = new LuaFilePackage();
				return io;
			}
		} // prop LuaLibraryIO

		/// <summary></summary>
		[LuaMember("package")]
		public dynamic LuaPackage
		{
			get
			{
				if (package == null)
				{
					package = new LuaLibraryPackage(this);
					package.loaded["package"] = package;
				}
				return package;
			}
		} // prop LuaPackage

		[LuaMember("os")]
		private static LuaType LuaLibraryOS => LuaType.GetType(typeof(LuaLibraryOS));

		#endregion

		/// <summary>Access to the assigned Lua script manager</summary>
		public Lua Lua => lua;
	} // class LuaGlobalPortable

	#endregion
}
