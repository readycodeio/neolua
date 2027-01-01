using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	public partial class Lua
	{
		internal LuaExtensionRegistry Extensions { get; } = new();

		/// <summary>Registers a static class's extension methods for this runtime. Register before compiling scripts.</summary>
		public void RegisterTypeExtension(Type type) => Extensions.Register(type);

		/// <summary>Registers a static method as an extension for this runtime. Register before compiling scripts.</summary>
		public void RegisterMethodExtension(MethodInfo method) => Extensions.Register(method);

		/// <summary>Registers matching static overloads for this runtime. Register before compiling scripts.</summary>
		public void RegisterMethodExtension(Type typeToExtend, Type type, string methodName)
			=> Extensions.Register(typeToExtend, type, methodName);
	}

	// LuaType descriptors are shared across engines. Index methods by CLR identity
	// here so even open generic receivers from different assemblies stay distinct.
	internal sealed class LuaExtensionRegistry
	{
		// Registration is rare. Publish immutable snapshots so binding never locks
		// the shared registry or exposes a mutable list to a reflection filter.
		private readonly object updateLock = new();
		private volatile ImmutableDictionary<Type, ImmutableList<MethodInfo>> methods = ImmutableDictionary<Type, ImmutableList<MethodInfo>>.Empty;

		internal (object Shared, object Local) Snapshot => (LuaType.SharedExtensions.methods, methods);

		internal void Register(Type type)
		{
			var info = type.GetTypeInfo();
			if (!info.IsSealed || !info.IsAbstract)
				throw new ArgumentException(String.Format(Properties.Resources.rsTypeExtentionInvalidType, type.Name));

			foreach (var method in info.DeclaredMethods)
				if (method.IsDefined(typeof(ExtensionAttribute), false) && method.GetParameters().Length != 0)
					Register(method);
		}

		internal void Register(Type receiver, Type type, string name)
		{
			foreach (var method in type.GetTypeInfo().DeclaredMethods)
				if (method.IsStatic && method.Name == name && method.GetParameters() is { Length: > 0 } parameters
					&& LuaType.ExtensionReceiver(parameters[0]) == receiver)
					Register(method);
		}

		internal void Register(MethodInfo method)
		{
			if (method?.GetParameters() is not { Length: > 0 } parameters)
				throw new ArgumentNullException(nameof(method));
			if (!method.IsStatic || !LuaMemberAccess.CanAccess(method, LuaMemberAccess.All))
				return;

			var key = LuaType.ExtensionReceiver(parameters[0]);
			if (key.ContainsGenericParameters)
			{
				if (key.IsConstructedGenericType)
					key = key.GetGenericTypeDefinition();
				else if (key.IsGenericParameter || key.IsArray)
					key = typeof(void); // T and T[] have no named generic definition.
				else
					return;
			}

			lock (updateLock)
			{
				var current = methods.GetValueOrDefault(key, ImmutableList<MethodInfo>.Empty);
				if (current.Contains(method))
					return;
				methods = methods.SetItem(key, current.Add(method));
				if (method.Name == "Deconstruct")
					LuaDeconstruction.Invalidate(this);
			}
		}

		internal static IEnumerable<MethodInfo> Find(LuaExtensionRegistry local, Type key, Type receiver,
			Func<IEnumerable<MemberInfo>, IEnumerable<MemberInfo>> filter, LuaMemberAccess module)
		{
			var shared = LuaType.SharedExtensions.methods.GetValueOrDefault(key);
			var own = local?.methods.GetValueOrDefault(key);
			if (shared == null && own == null)
				return Array.Empty<MethodInfo>();

			IEnumerable<MemberInfo> candidates = shared == null || own == null ? shared ?? own : shared.Union(own);
			return Applicable(filter == null ? candidates : filter(candidates), key, receiver, module);
		}

		private static IEnumerable<MethodInfo> Applicable(IEnumerable<MemberInfo> candidates, Type key, Type receiver, LuaMemberAccess module)
		{
			foreach (MethodInfo method in candidates)
			{
				if (key == typeof(void))
				{
					var first = LuaType.ExtensionReceiver(method.GetParameters()[0]);
					if (first.IsArray && (!receiver.IsArray || first.GetArrayRank() != receiver.GetArrayRank()))
						continue;
				}
				if (LuaMemberAccess.CanAccess(method, module))
					yield return method;
			}
		}
	}
}
