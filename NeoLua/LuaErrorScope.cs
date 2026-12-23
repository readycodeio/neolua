using System;

namespace Neo.IronLua
{
	// Handlers run synchronously. Each managed coroutine has its own thread,
	// and child tasks must not capture the exception via ExecutionContext.
	internal readonly struct LuaErrorScope : IDisposable
	{
		[ThreadStatic]
		private static Exception current;
		[ThreadStatic]
		private static (Exception Error, object Value) handled;
		[ThreadStatic]
		private static bool isProtected;
		[ThreadStatic]
		private static bool blockYield;
		private readonly bool previousBlockYield;
		private readonly bool previousProtected;
		private readonly Exception previous;
		private readonly (Exception Error, object Value) previousHandled;

		internal LuaErrorScope(Exception error, bool allowYield = true)
		{
			previousBlockYield = blockYield;
			blockYield |= !allowYield;
			previousProtected = isProtected;
			isProtected = true;
			previous = current;
			current = error;
			previousHandled = handled;
			handled = default;
		}

		internal static bool IsProtected => isProtected;

		internal static Exception Current => current;

		internal static bool BlocksYield => blockYield || current != null;

		internal static LuaErrorScope EnterProtectedCall(bool allowYield = true) => new(current, allowYield);

		// During unwinding the handler has already returned, so clr.exception
		// must be restored while its result remains available to each __close.
		internal static bool RecordHandled(Exception error, object value)
		{
			handled = (error, value);
			return true;
		}

		internal static object UnwindValue(Exception error)
			=> ReferenceEquals(handled.Error, error)
				? handled.Value
				: LuaGlobal.ErrorValue(LuaGlobal.Unwrap(error));

		public void Dispose()
		{
			blockYield = previousBlockYield;
			isProtected = previousProtected;
			current = previous;
			handled = previousHandled;
		}
	}
}
