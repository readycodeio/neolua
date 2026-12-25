using System;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	public partial class Lua
	{
		// Track the exact delegate, since a host can reuse a method with another target.
		private ConditionalWeakTable<Delegate, object> dumpFunctions;

		private Func<object, object, string> dumpMember;
		internal Func<object, object, string> DumpMember => dumpMember ??= DumpFunction;

		// A saved library function can be passed to another chunk or engine.
		// Restore the previous caller on host re-entry, including exceptional exits.
		internal readonly struct DumpScope : IDisposable
		{
			[ThreadStatic]
			private static LuaChunk caller;
			private readonly LuaChunk previous;

			internal DumpScope(LuaChunk chunk)
			{
				previous = caller;
				caller = chunk;
			}

			internal static LuaChunk Current => caller ?? LuaThread.Resumer;

			internal static bool Allows(Lua engine)
				=> Current is not LuaChunk chunk || (chunk.AllowsDump && ReferenceEquals(chunk.Lua, engine));

			public void Dispose() => caller = previous;
		}

		internal bool AllowsDump(LuaCompileOptions options)
			=> DumpEnabled && (options == null || (options.GetType() == typeof(LuaCompileOptions) && options.DynamicSandbox == null));

		internal T RegisterDumpFunction<T>(T function, LuaSource source = null) where T : Delegate
		{
			System.Threading.LazyInitializer.EnsureInitialized(ref dumpFunctions).GetOrCreateValue(function);
			return LuaEmit.RegisterLuaFunction(function, source);
		}

		private string DumpFunction(object value, object strip = null)
		{
			if (!DumpEnabled || !DumpScope.Allows(this) || value is not Delegate function || dumpFunctions == null || !dumpFunctions.TryGetValue(function, out _))
				throw new LuaRuntimeException("unable to dump given function", 1, true);

			try
			{
				using var stream = new MemoryStream();
				using var writer = new BinaryWriter(stream);
				LuaDumpClosure.Write(writer, function);
				LuaDumpMethod.Write(writer, function.Method, strip is not (null or false));
				writer.Flush();
				return SealDump(stream.ToArray());
			}
			catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException or IOException)
			{
				throw new LuaRuntimeException("unable to dump given function", 1, true);
			}
		}

		internal object LoadDump(string frame, Assembly module)
		{
			try
			{
				using var stream = new MemoryStream(OpenDump(frame), writable: false);
				using var reader = new BinaryReader(stream);
				var target = LuaDumpClosure.Read(reader, this, module);
				var method = LuaDumpMethod.Read(reader, target);
				if (stream.Position != stream.Length)
					throw new InvalidDataException();

				// Bind the hidden expression-tree Closure argument to the newly built target.
				var signature = method.GetParameters().Skip(1).Select(p => p.ParameterType).Append(method.ReturnType);
				var type = Expression.GetDelegateType(signature.ToArray());
				return RegisterDumpFunction(method.CreateDelegate(type, target));
			}
			catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or InvalidOperationException
				or IOException or InvalidProgramException or MemberAccessException or TypeLoadException or OverflowException)
			{
				return new LuaResult(null, "invalid or incompatible binary chunk");
			}
		}
	}
}
