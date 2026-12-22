using System;
using System.Reflection;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Neo.IronLua
{
	// Collect frames only on demand. LuaExceptionDebugger supplies source positions
	// when enabled. Ordinary expression-tree compilation still names Lua functions.
	internal static class LuaTraceback
	{
		internal static object Debug(object message, object level)
		{
			if (message != null && message is not string)
			{
				if (!LuaEmit.IsLuaNumber(message.GetType()))
					return message;
				message = LuaGlobal.LuaToString(message);
			}

			var first = 1;
			if (level != null && !Int32.TryParse(LuaGlobal.LuaToString(level),
				NumberStyles.Integer, CultureInfo.InvariantCulture, out first))
				throw new LuaRuntimeException("bad argument #2 to 'debug.traceback' (integer expected)", 1, true);

			var text = new StringBuilder();
			if (message != null)
				text.Append(message).Append('\n');
			text.Append("stack traceback:");
			if (first == 0)
				text.Append("\n\t[C]: in function 'debug.traceback'");
			if (first >= 0)
				AppendFrames(text, LuaErrorScope.Current, false, first - 1);
			return text.ToString();
		}

		internal static string Clr()
		{
			var text = new StringBuilder("stack traceback:");
			var error = LuaErrorScope.Current;
			if (error == null)
				AppendFrames(text, null, true, 0);
			else
				AppendException(text, error);
			return text.ToString();
		}

		private static void AppendException(StringBuilder text, Exception error)
		{
			text.Append('\n').Append(error.GetType().FullName).Append(": ").Append(error.Message);
			AppendFrames(text, error, true, 0);
			if (error is AggregateException aggregate)
			{
				var index = 0;
				foreach (var cause in aggregate.Flatten().InnerExceptions)
				{
					text.Append("\n--- aggregate cause ").Append(++index).Append(" ---");
					AppendException(text, cause);
				}
			}
			else if (error.InnerException != null)
			{
				text.Append("\n--- inner exception ---");
				AppendException(text, error.InnerException);
			}
		}

		private static bool IsDispatchFrame(MethodBase method)
		{
			var type = method.DeclaringType;
			return type == null || type == typeof(LuaTraceback) || type == typeof(LuaChunk) ||
				type == typeof(Delegate) || type.Namespace is "System.Dynamic" or "System.Reflection" ||
				(type == typeof(LuaTable) && method.Name == nameof(LuaTable.InvokeDirect)) ||
				(type == typeof(LuaGlobal) && method.Name is "ProtectedCall" or "HandleError" or "DoChunk" or "LuaPCall" or "LuaXPCall");
		}

		private static void AppendFrames(StringBuilder text, Exception error, bool includeClr, int skip)
		{
			var stack = error == null ? new StackTrace(true) : new StackTrace(error, true);
			var recorded = error?.Data[LuaRuntimeException.ExceptionDataKey] as LuaExceptionData;
			for (var i = 0; i < stack.FrameCount; i++)
			{
				var frame = recorded != null && i < recorded.Count
					? recorded[i] : LuaExceptionData.GetStackFrame(stack.GetFrame(i));
				var method = frame.Method;
				if (method == null)
					continue;

				if (frame.Type == LuaStackFrameType.Lua ||
					(method is MethodInfo info && LuaEmit.IsLuaFunction(info)))
				{
					if (skip-- > 0)
						continue;
					text.Append("\n\t[Lua] ").Append(frame.MethodName);
				}
				else
				{
					if (!includeClr || IsDispatchFrame(method))
						continue;
					text.Append("\n\t[CLR] ").Append(method.DeclaringType.FullName).Append('.').Append(method.Name);
				}
				if (!String.IsNullOrEmpty(frame.FileName))
					text.Append(" at ").Append(frame.FileName).Append(':').Append(frame.LineNumber);
			}
		}
	}
}
