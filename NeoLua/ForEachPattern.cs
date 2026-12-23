using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	/// <summary>What C#'s foreach calls on a type: its own GetEnumerator, or an extension declared beside the type or beside
	/// one of its type arguments. Null for a type only known as an object.</summary>
	internal sealed class ForEachPattern
	{
		private static readonly ConcurrentDictionary<Type, ForEachPattern> known = new ConcurrentDictionary<Type, ForEachPattern>();

		public MethodInfo GetEnumerator { get; private set; }
		public MethodInfo MoveNext { get; private set; }
		public PropertyInfo Current { get; private set; }
		public MethodInfo Dispose { get; private set; }

		public static ForEachPattern Find(Type type)
			=> type == typeof(object) || type == typeof(LuaResult) || typeof(LuaTable).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type)
				? null
				: known.GetOrAdd(type, Create);

		private static ForEachPattern Create(Type type)
		{
			const BindingFlags members = BindingFlags.Public | BindingFlags.Instance;

			// The most specific extension wins in C#: one for exactly this type before a generic one
			var getEnumerator = type.GetMethod("GetEnumerator", members, null, Type.EmptyTypes, null) ?? FindExtension(type);
			var moveNext = getEnumerator?.ReturnType.GetMethod("MoveNext", members, null, Type.EmptyTypes, null);
			var current = getEnumerator?.ReturnType.GetProperty("Current", members);
			if (moveNext?.ReturnType != typeof(bool) || current == null || current.PropertyType == typeof(object))
				return null;

			return new ForEachPattern
			{
				GetEnumerator = getEnumerator,
				MoveNext = moveNext,
				Current = current,
				Dispose = getEnumerator.ReturnType.GetMethod("Dispose", members, null, Type.EmptyTypes, null)
			};
		} // func Create

		private static MethodInfo FindExtension(Type type)
			=> type.GetGenericArguments().Append(type).Select(c => c.Assembly).Distinct()
				.SelectMany(c => c.GetExportedTypes())
				.Where(c => c.IsAbstract && c.IsSealed && c.IsDefined(typeof(ExtensionAttribute), false))
				.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Static))
				.FirstOrDefault(c => c.Name == "GetEnumerator" && !c.IsGenericMethodDefinition
					&& c.GetParameters() is var p && p.Length == 1 && p[0].ParameterType == type);
	} // class ForEachPattern
}
