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
using System.Dynamic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Neo.IronLua
{
	#region -- enum LuaMethodEnumerate ------------------------------------------------

	///////////////////////////////////////////////////////////////////////////////
	/// <summary>Enumeration type.</summary>
	public enum LuaMethodEnumerate
	{
		/// <summary>Enumerate only public static methods.</summary>
		Static,
		/// <summary>Enumerate public instance methods and extensions available to the declared type.</summary>
		Typed,
		/// <summary>Enumerate public instance methods and extensions on implemented interfaces.</summary>
		Dynamic
	} // enum LuaMethodEnumerate

	#endregion

	#region -- interface ILuaTypeResolver ---------------------------------------------

	/// <summary>Interface to the logic, that resolves the types.</summary>
	public interface ILuaTypeResolver
	{
		/// <summary>Gets called before the resolve of a assembly.</summary>
		void Refresh();
		/// <summary>Resolves the type.</summary>
		/// <param name="sTypeName">Name of the type.</param>
		/// <returns></returns>
		Type GetType(string sTypeName);
		/// <summary>Version used to determine when to resolve types again.</summary>
		int Version { get; }
	} // interface ILuaTypeResolver

	#endregion

	#region -- class LuaSimpleTypeResolver --------------------------------------------

	/// <summary>Simple resolver, that iterates over a list of static assemblies.</summary>
	public class LuaSimpleTypeResolver : ILuaTypeResolver
	{
		private readonly List<Assembly> assemblies = new List<Assembly>();

		/// <summary>Creates a simple type resolver.</summary>
		public LuaSimpleTypeResolver()
		{
			Add(typeof(string).GetTypeInfo().Assembly);
			Add(GetType().GetTypeInfo().Assembly);
		} // ctor

		/// <summary>Appends a new assembly for the search.</summary>
		/// <param name="assembly">Assembly</param>
		public void Add(Assembly assembly)
		{
			lock (assemblies)
			{
				if (assemblies.IndexOf(assembly) == -1)
					assemblies.Add(assembly);
			}
		} // proc Add

		void ILuaTypeResolver.Refresh() { }

		Type ILuaTypeResolver.GetType(string sTypeName)
		{
			lock (assemblies)
			{
				foreach (var assembly in assemblies)
				{
					var type = assembly.ExportedTypes.FirstOrDefault(c => c.FullName == sTypeName);
					if (type != null)
						return type;
				}
				return null;
			}
		} // func ILuaTypeResolver.GetType

		int ILuaTypeResolver.Version
		{
			get
			{
				lock (assemblies)
					return assemblies.Count;
			}
		} // prop Version
	} // class LuaSimpleTypeResolver

	#endregion

	#region -- class LuaType ----------------------------------------------------------

	/// <summary>Base class for the Type-Wrapper.</summary>
	public sealed class LuaType : IDynamicMetaObjectProvider, IEquatable<Type>
	{
		private const int resolvedAsNamespace = -1; // type is resolved as a namespace
		private const int resolvedAsType = -2; // type resolved
		private const int resolvedAsRoot = -3; // root type

		#region -- class LuaTypeMetaObject --------------------------------------------

		private class LuaTypeMetaObject : DynamicMetaObject
		{
			#region -- Ctor/Dtor ------------------------------------------------------

			public LuaTypeMetaObject(Expression expression, LuaType value)
				: base(expression, BindingRestrictions.Empty, value)
			{
			} // ctor

			#endregion

			#region -- BindGetMember --------------------------------------------------

			public override DynamicMetaObject BindGetMember(GetMemberBinder binder)
			{
				var luaType = ((LuaType)Value);
				var type = luaType.Type;
				var restrictions = BindingRestrictions.GetInstanceRestriction(Expression, Value);

				if (type == typeof(LuaLibraryString) && binder.Name == "dump" && Lua.GetRuntime(binder) is Lua engine)
					return new DynamicMetaObject(Expression.Constant(engine.DumpMember), restrictions);

				if (type == typeof(LuaLibraryMath) && Lua.GetRuntime(binder) is Lua mathEngine)
				{
					if (binder.Name == nameof(LuaLibraryMath.random))
						return new DynamicMetaObject(Expression.Constant(mathEngine.RandomState.Draw), restrictions);
					if (binder.Name == nameof(LuaLibraryMath.randomseed))
						return new DynamicMetaObject(Expression.Constant(mathEngine.RandomState.Reseed), restrictions);
				}

				if (ReferenceEquals(luaType, Clr) && binder.Name == "traceback")
					return new DynamicMetaObject(Expression.Constant((Func<string>)LuaTraceback.Clr), restrictions);

				if (ReferenceEquals(luaType, Clr) && binder.Name == "exception")
				{
					// Read at execution time, never capture an exception in a cached rule.
					Expression<Func<object>> read = () => LuaErrorScope.Current;
					return new DynamicMetaObject(read.Body, restrictions);
				}

				if (type != null) // there is a valid type
				{
					Expression expr;
					var r = LuaEmit.TryGetMember(null, type, binder.Name, binder.IgnoreCase, out expr, (binder as ILuaBinder)?.Module,
						(binder as Lua.LuaGetMemberBinder)?.ReadMode ?? LuaMemberRead.Callable);
					if (r == LuaTryGetMemberReturn.ValidExpression)
					{
						return new DynamicMetaObject(Lua.EnsureType(expr, binder.ReturnType), restrictions);
					}
					else if (r == LuaTryGetMemberReturn.NotReadable)
					{
						return new DynamicMetaObject(
							Lua.ThrowExpression(
								String.Format(Properties.Resources.rsMemberNotReadable, type.Name, binder.Name),
								binder.ReturnType
							),
							restrictions
						);
					}
					else
						return new DynamicMetaObject(Expression.Default(binder.ReturnType), restrictions);
				}
				else
				{
					// Namespaces can resolve to types after a new assembly loads.
					// Rebind then so the original namespace rule cannot expose an internal type.
					var child = LuaType.GetType(luaType.AddType(binder.Name, binder.IgnoreCase, null));
					var childType = child.Type;
					var update = GetUpdateCondition();
					if (childType == null && child.resolvedVersion >= 0)
						update = Expression.OrElse(update, Expression.NotEqual(
							Expression.Property(Expression.Constant(child), Lua.TypeTypePropertyInfo), Expression.Constant(null, typeof(Type))));
					var visible = childType == null || LuaMemberAccess.CanAccess(childType, (binder as ILuaBinder)?.Module);
					return new DynamicMetaObject(Expression.Condition(update, binder.GetUpdateExpression(binder.ReturnType),
						Expression.Constant(visible ? child : null, binder.ReturnType)), restrictions);
				}
			} // func BindGetMember

			#endregion

			#region -- BindSetMember --------------------------------------------------

			public override DynamicMetaObject BindSetMember(SetMemberBinder binder, DynamicMetaObject value)
			{
				var luaType = (LuaType)Value;
				var type = luaType;
				var restrictions = BindingRestrictions.GetInstanceRestriction(Expression, Value);

				if (ReferenceEquals(luaType, Clr) && binder.Name == "exception")
					return new DynamicMetaObject(Lua.ThrowExpression("clr.exception is read-only", binder.ReturnType), restrictions);

				if (type is not null)
				{
					Expression result;
					var r = LuaEmit.TrySetMember(null, type, binder.Name, binder.IgnoreCase,
						(setType) =>
						{
							try
							{
								return LuaEmit.ConvertWithRuntime(Lua.GetRuntime(binder), value.Expression, value.LimitType, setType, (binder as ILuaBinder)?.Module);
							}
							catch (LuaEmitException e)
							{
								return Lua.ThrowExpression(e.Message, setType);
							}
						},
						out result, (binder as ILuaBinder)?.Module);

					if (r == LuaTrySetMemberReturn.ValidExpression)
						return new DynamicMetaObject(Lua.EnsureType(result, binder.ReturnType), restrictions.Merge(Lua.GetSimpleRestriction(value)));
					else
					{
						return new DynamicMetaObject(
							Lua.ThrowExpression(String.Format(
								r == LuaTrySetMemberReturn.NotWritable ? Properties.Resources.rsMemberNotWritable : Properties.Resources.rsMemberNotResolved,
								type.Name, binder.Name), binder.ReturnType),
							restrictions
						);
					}
				}
				else
				{
					var expr = Expression.Condition(
						GetUpdateCondition(),
						binder.GetUpdateExpression(binder.ReturnType),
						Lua.ThrowExpression(String.Format(Properties.Resources.rsMemberNotWritable, "LuaType", binder.Name), binder.ReturnType)
					);
					return new DynamicMetaObject(expr, restrictions);
				}
			} // proc BindSetMember

			#endregion

			#region -- BindGetIndex ---------------------------------------------------

			private static bool IsTypeCombatibleType(Type type)
				=> typeof(Type).GetTypeInfo().IsAssignableFrom(type.GetTypeInfo());

			private const string ScopedTypeError = "Cannot use a scoped view as an array element or generic argument.";

			// A cached rule can receive different LuaType instances on every call.
			private static LuaType CheckTypeArgument(LuaType type)
				=> type.Type?.IsByRefLike == true ? throw new LuaRuntimeException(ScopedTypeError, null) : type;

			private static Expression CheckedTypeArgument(DynamicMetaObject mo)
				=> Expression.Call(typeof(LuaTypeMetaObject), nameof(CheckTypeArgument), null, ConvertToLuaType(mo));

			private static Expression ConvertToLuaType(DynamicMetaObject mo)
			{
				if (mo.LimitType == typeof(LuaType))
					return Lua.EnsureType(mo.Expression, typeof(LuaType));
				else
					return Expression.Call(Lua.TypeGetTypeMethodInfoArgType, Lua.EnsureType(mo.Expression, typeof(Type)));
			} // func ConvertToLuaType

			public override DynamicMetaObject BindGetIndex(GetIndexBinder binder, DynamicMetaObject[] indexes)
			{
				var luaType = (LuaType)Value;

				if (indexes.Length == 0) // [], create an array type rank 1
				{
					return new DynamicMetaObject(
						Expression.Call(CheckedTypeArgument(this),
							Lua.TypeMakeArrayLuaTypeMethodInfo,
							Expression.Constant(1),
							Expression.Constant(false)
						),
						BindingRestrictions.GetTypeRestriction(Expression, typeof(LuaType))
					);
				}
				else
				{
					if (indexes.Any(c => !c.HasValue))
						return binder.Defer(indexes);

					if ((luaType.Type == typeof(LuaLibraryString) || luaType.Type == typeof(LuaLibraryMath)) && indexes.Length == 1
						&& indexes[0].Value is string name && Lua.GetRuntime(binder) is Lua engine)
					{
						var member = BindGetMember(new Lua.LuaGetMemberBinder(engine, name, (binder as ILuaBinder)?.Module));
						var key = Lua.EnsureType(indexes[0].Expression, typeof(string));
						var guard = BindingRestrictions.GetExpressionRestriction(Expression.Equal(key, Expression.Constant(name)));
						return new DynamicMetaObject(member.Expression, member.Restrictions.Merge(Lua.GetSimpleRestriction(indexes[0])).Merge(guard));
					}

					// Look up the current key each time the site runs. Indexing a
					// concrete type still constructs a generic type or an array.
					if (ReferenceEquals(luaType, Clr) && indexes.Length == 1 && indexes[0].LimitType == typeof(string))
						return new DynamicMetaObject(
							Expression.Call(typeof(LuaType), nameof(GetBuiltinType), null, Lua.EnsureType(indexes[0].Expression, typeof(string))),
							BindingRestrictions.GetInstanceRestriction(Expression, Value).Merge(Lua.GetSimpleRestriction(indexes[0])));

					// all indexes are types -> create a generic luatype
					if (indexes.All(c => c.LimitType == typeof(LuaType) || IsTypeCombatibleType(c.LimitType)))
					{
						return new DynamicMetaObject(
							Expression.Call(CheckedTypeArgument(this),
								Lua.TypeMakeGenericLuaTypeMethodInfo,
								Expression.NewArrayInit(typeof(LuaType),
									from c in indexes
									select CheckedTypeArgument(c)
								),
								Expression.Constant(false)
							),
							BindingRestrictions.GetTypeRestriction(Expression, typeof(LuaType)).Merge(Lua.GetMethodSignatureRestriction(null, indexes))
						);
					}
					else // create an array instance
					{
						return new DynamicMetaObject(
							luaType.Type?.IsByRefLike == true ? Lua.ThrowExpression(ScopedTypeError) : Expression.NewArrayBounds(luaType.Type,
								from c in indexes
								select LuaEmit.ConvertWithRuntime(Lua.GetRuntime(binder), c.Expression, c.LimitType, typeof(int))
							),
							BindingRestrictions.GetInstanceRestriction(Expression, Value).Merge(Lua.GetMethodSignatureRestriction(null, indexes))
						);
					}
				}
			} // func BindGetIndex

			#endregion

			#region -- BindSetIndex ---------------------------------------------------

			public override DynamicMetaObject BindSetIndex(SetIndexBinder binder, DynamicMetaObject[] indexes, DynamicMetaObject value)
			{
				return new DynamicMetaObject(
					Lua.ThrowExpression(Properties.Resources.rsIndexNotFound, binder.ReturnType),
					BindingRestrictions.GetTypeRestriction(Expression, LimitType)
				);
			} // func BindSetIndex

			#endregion

			#region -- BindInvokeMember -----------------------------------------------

			public override DynamicMetaObject BindInvokeMember(InvokeMemberBinder binder, DynamicMetaObject[] args)
			{
				var luaType = (LuaType)Value;
				var type = luaType.Type;
				var stringComparison = binder.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
				var restrictions = BindingRestrictions.GetInstanceRestriction(Expression, Value);

				if (args.Length == 0 && String.Compare(binder.Name, nameof(Object.GetType), stringComparison) == 0) // :GetType is always existent
				{
					return new DynamicMetaObject(
						Lua.EnsureType(
							Expression.Property(Lua.EnsureType(Expression, typeof(LuaType)), Lua.TypeTypePropertyInfo),
							binder.ReturnType
						),
						restrictions
					);
				}
				else if (type == null) // type not resolved
				{
					Expression expr;

					var fallback = binder.FallbackInvokeMember(this, args, new DynamicMetaObject(Lua.ThrowExpression(String.Format(Properties.Resources.rsParseUnknownType, luaType.FullName), binder.ReturnType), restrictions));
					expr = fallback.Expression;
					restrictions = restrictions.Merge(fallback.Restrictions);

					// create a updatable expression
					expr = Expression.Condition(
						 GetUpdateCondition(),
						 binder.GetUpdateExpression(binder.ReturnType),
						 expr
					 );

					return new DynamicMetaObject(expr, restrictions);
				}
				else if (type == typeof(LuaLibraryMath) && binder is Lua.LuaInvokeMemberBinder { Lua: not null } mathCall
					&& binder.Name is nameof(LuaLibraryMath.random) or nameof(LuaLibraryMath.randomseed))
				{
					// Keep Lua colon calls off the legacy static CLR random generator.
					Func<string, object[], object> reject = mathCall.Lua.RandomState.RejectMethodCall;
					var call = new CallInfo(args.Length + 1, binder.CallInfo.ArgumentNames);
					var values = args.Select(a => a.Expression).Prepend(Expression.Constant(binder.Name)).Prepend(Expression.Constant(reject));
					return new DynamicMetaObject(Expression.Dynamic(mathCall.Lua.GetInvokeBinder(call), binder.ReturnType, values), restrictions);
				}
				else if (binder is Lua.LuaInvokeMemberBinder && !LuaGlobal.IsStaticLibrary(type) && binder.Name != "ctor")
				{
					// Lua colon syntax passes the receiver. Only instance members of
					// the type object itself qualify, never the represented type's statics.
					return binder.FallbackInvokeMember(this, args, new DynamicMetaObject(
						Lua.ThrowExpression($"Use '.' to call static member '{luaType.FullName}.{binder.Name}'.", binder.ReturnType), restrictions));
				}
				else // type existing
				{
					restrictions = restrictions.Merge(Lua.GetMethodSignatureRestriction(null, args, matchResults: true));
					try
					{
						// search for a member
						Expression expr;
						if (LuaEmit.TryInvokeMember<DynamicMetaObject>(Lua.GetRuntime(binder), luaType, null, binder.CallInfo, args, binder.Name, binder.IgnoreCase, a => a.Expression, a => a.LimitType, true, out expr, (binder as ILuaBinder)?.Module))
							return new DynamicMetaObject(Lua.EnsureType(expr, binder.ReturnType), restrictions);
						else
						{
							if (String.Compare(binder.Name, "ctor", stringComparison) == 0)
								return BindNewObject(luaType, binder.CallInfo, args, binder.ReturnType, (binder as ILuaBinder)?.Module);
							else
								return binder.FallbackInvokeMember(this, args, new DynamicMetaObject(Lua.ThrowExpression(String.Format(Properties.Resources.rsMemberNotResolved, luaType.FullName, binder.Name), binder.ReturnType), restrictions));
						}
					}
					catch (LuaEmitException e)
					{
						return binder.FallbackInvokeMember(this, args, new DynamicMetaObject(Lua.ThrowExpression(e.Message, binder.ReturnType), restrictions));
					}
				}
			} // func BindInvokeMember

			#endregion

			#region -- BindInvoke -----------------------------------------------------

			public override DynamicMetaObject BindInvoke(InvokeBinder binder, DynamicMetaObject[] args)
			{
				var luaType = (LuaType)Value;
				var type = luaType.Type;

				if (type == null) // type not resolved
				{
					var restrictions = BindingRestrictions.GetInstanceRestriction(Expression, Value);

					var fallback = binder.FallbackInvoke(this, args, new DynamicMetaObject(Lua.ThrowExpression(Properties.Resources.rsNullReference, binder.ReturnType), restrictions));

					return new DynamicMetaObject(
						Expression.Condition(
							GetUpdateCondition(),
							binder.GetUpdateExpression(binder.ReturnType),
							fallback.Expression
						),
						restrictions.Merge(fallback.Restrictions)
					);
				}
				else if (type.IsArray) // is this a array type -> initialize the array
				{
					if (args.Any(a => a.Value is LuaReference))
						return new DynamicMetaObject(Lua.ThrowExpression("An array initializer cannot accept ref arguments.", binder.ReturnType),
							BindingRestrictions.GetInstanceRestriction(Expression, Value).Merge(Lua.GetMethodSignatureRestriction(null, args)));

					var module = Expression.Constant((binder as ILuaBinder)?.Module, typeof(Assembly));
					Expression expr;
					if (args.Length == 1)
					{
						expr = Expression.Call(Lua.InitArray1MethodInfo,
							Expression.Constant(type.GetElementType()),
							Lua.EnsureType(args[0].Expression, typeof(object)), module
						);
					}
					else
					{
						expr = Expression.Call(Lua.InitArrayNMethodInfo,
								 Expression.Constant(type.GetElementType()),
								 Expression.NewArrayInit(typeof(object), from a in args select Lua.EnsureType(a.Expression, typeof(object))), module
						);
					}

					return new DynamicMetaObject(expr, BindingRestrictions.GetInstanceRestriction(Expression, Value).Merge(Lua.GetMethodSignatureRestriction(null, args)));
				}
				else // call the constructor
					return BindNewObject(luaType, binder.CallInfo, args, binder.ReturnType, (binder as ILuaBinder)?.Module);
			} // func BindInvoke

			#endregion

			#region -- BindConvert ----------------------------------------------------

			public override DynamicMetaObject BindConvert(ConvertBinder binder)
			{
				if (binder.Type == typeof(Type))
				{
					return new DynamicMetaObject(
						Lua.EnsureType(Expression.Property(Lua.EnsureType(Expression, typeof(LuaType)), Lua.TypeTypePropertyInfo), typeof(Type)),
						BindingRestrictions.GetTypeRestriction(Expression, typeof(LuaType))
					);
				}
				return base.BindConvert(binder);
			} // func BindConvert

			#endregion

			#region -- BindNewObject --------------------------------------------------

			private DynamicMetaObject BindNewObject(LuaType luaType, CallInfo callInfo, DynamicMetaObject[] args, Type returnType, LuaMemberAccess module)
			{
				var restrictions = BindingRestrictions.GetInstanceRestriction(Expression, Value)
					.Merge(Lua.GetMethodSignatureRestriction(null, args, matchResults: true));
				try
				{
					var expr = LuaEmit.NewObject(null, luaType.Type, callInfo, args, mo => mo.Expression, mo => mo.LimitType, false, module);
					return new DynamicMetaObject(Lua.EnsureType(expr, returnType, true), restrictions);
				}
				catch (LuaEmitException e)
				{
					return new DynamicMetaObject(Lua.ThrowExpression(e.Message, returnType), restrictions);
				}
			} // func BindNewObject

			#endregion

			private BinaryExpression GetUpdateCondition()
			{
				return Expression.NotEqual(
						Expression.Property(Expression.Convert(Expression, typeof(LuaType)), Lua.TypeTypePropertyInfo),
						Expression.Constant(null, typeof(Type))
				);
			} // func GetUpdateCondition

			public override IEnumerable<string> GetDynamicMemberNames()
				=> ((LuaType)Value).namespaceIndex.Keys;
		} // class LuaTypeMetaObject

		#endregion

		private static readonly object currentTypeLock = new object();

		private readonly LuaType parent;    // Access to parent type or namespace
		private LuaType baseType;           // If the type is inherited, then this points to the base type
		private Lazy<LuaType[]> implementedInterfaces; // Interfaces, that this type implements
		private Type type;                  // Type that is represented, null if it is not resolved until now

		private readonly string name;               // Name of the unresolved type or namespace
		private readonly string fullName;           // Holds the full name of the type
		private string aliasName = null;            // Current alias name

		private int resolvedVersion;                    // Number of loaded assemblies or -1 if the type is resolved as a namespace
		private object resolveArguments;

		private Dictionary<string, int> namespaceIndex = null; // Index to speed up the search in big namespaces
		private List<MethodInfo> extensionMethods = null; // List of extension methods
		private List<MethodInfo> genericExtensionMethods = null; // List of extension methods for the generic definition

		#region -- Ctor/GetMetaObject -------------------------------------------------

		private LuaType()
			: this(null, null, resolvedAsRoot, null)
		{
			this.baseType = null;
		} // ctor

		private LuaType(LuaType parent, string name, int resolvedVersion, object resolveArguments)
		{
			if (resolvedVersion != resolvedAsRoot)
			{
				if (String.IsNullOrEmpty(name))
					throw new ArgumentNullException();
				else if (parent is null)
					throw new ArgumentNullException();
			}

			this.parent = parent;
			this.resolvedVersion = resolvedVersion;
			this.resolveArguments = resolveArguments;
			this.name = name;

			// set full name
			if (parent is null)
				fullName = String.Empty;
			else if (parent.parent is null)
				fullName = name;
			else if (name[0] != '[')  // is generic type or array
				if (parent.IsNamespace)
					fullName = parent.fullName + "." + name;
				else
					fullName = parent.fullName + "+" + name;
			else
				fullName = parent.fullName + name;
		} // ctor

		/// <summary></summary>
		/// <returns></returns>
		public override int GetHashCode()
			=> fullName.GetHashCode();

		/// <summary></summary>
		/// <param name="other"></param>
		/// <returns></returns>
		public override bool Equals(object other)
		{
			if (other is LuaType o)
				return fullName == o.fullName && type == o.type;
			else if (other is Type t)
				return Equals(t);
			else
				return false;
		} // func Equals

		/// <summary></summary>
		/// <param name="other"></param>
		/// <returns></returns>
		public bool Equals(Type other)
			=> other != null && Type == other;

		/// <summary></summary>
		/// <returns></returns>
		public override string ToString()
			=> $"LuaType: {{Name={name}, Fullname={fullName}}}";

		/// <summary>Gets the dynamic interface of a type</summary>
		/// <param name="parameter"></param>
		/// <returns></returns>
		DynamicMetaObject IDynamicMetaObjectProvider.GetMetaObject(Expression parameter)
			=> new LuaTypeMetaObject(parameter, this);

		#endregion

		#region -- ResolveType, SetType -----------------------------------------------

		private void ResolveType()
		{
			if (resolvedVersion >= 0) // Namespace, there is no type
			{
				bool typeResolved;

				// new assembly loaded?
				typeResolver.Refresh();
				if (resolvedVersion != typeResolver.Version)
				{
					// check the resolve arguments
					if (resolveArguments == null) // resolve normal unknown type
					{
						typeResolved = SetType(typeResolver.GetType(FullName));
					}
					else if (resolveArguments is Type typeArgument) // resolve normal known type
					{
						typeResolved = SetType(typeArgument);
					}
					else if (resolveArguments is int arrayLength) // create an array
					{
						if (parent.Type != null)
							typeResolved = SetType(parent.MakeArrayClrType(arrayLength));
						else
							typeResolved = false;
					}
					else if (resolveArguments is LuaType[] genericArguments) // create a generic type
					{
						typeResolved = SetType(parent.MakeGenericClrType(genericArguments, false));
					}
					else
						throw new InvalidOperationException();

					// Update the resolver version
					if (typeResolved)
					{
						resolveArguments = null;
						resolvedVersion = resolvedAsType;
					}
					else
						resolvedVersion = typeResolver.Version;
				}
			}
		} // func GetItemType

		private bool SetType(Type type)
		{
			if (type == null)
				return false;
			else
			{
				var typeInfo = type.GetTypeInfo();

				if (typeInfo.IsGenericTypeDefinition) // it is only a type definition
					return false;
				else
				{
					// set the value
					this.type = type;

					// update known types
					lock (knownTypes)
					{
						var index = GetTypeIndex(this);
						knownTypes[type] = index;
						knownTypeStrings.TryAdd(fullName, index);
					}

					// update the base type
					baseType = typeInfo.BaseType == null ? null : GetType(typeInfo.BaseType);

					// update implemented types
					implementedInterfaces = new Lazy<LuaType[]>(() => (from c in typeInfo.ImplementedInterfaces select GetType(c)).ToArray(), true);
				}

				return true;
			}
		} // proc SetType

		#endregion

		#region -- Extensions ---------------------------------------------------------

		private static LuaType ExtensionOwner(Type receiver)
		{
			if (!receiver.ContainsGenericParameters)
				return GetType(receiver);
			if (receiver.IsConstructedGenericType)
				return GetType(receiver.GetGenericTypeDefinition().FullName);

			// T and T[] have no named generic definition. Check these once on the
			// original receiver, not again when walking its bases and interfaces.
			return receiver.IsGenericParameter || receiver.IsArray ? clr : null;
		}

		private void RegisterExtension(MethodInfo method, bool genericReceiver)
		{
			if (!method.IsStatic || !LuaMemberAccess.CanAccess(method, LuaMemberAccess.All))
				return;

			lock (currentTypeLock)
			{
				var methods = genericReceiver
					? genericExtensionMethods ??= new List<MethodInfo>()
					: extensionMethods ??= new List<MethodInfo>();
				if (!methods.Contains(method))
				{
					methods.Add(method);
					if (method.Name == "Deconstruct")
						LuaDeconstruction.Invalidate();
				}
			}
		}

		private static IEnumerable<MethodInfo> GenericExtensions(LuaType owner, Type receiver,
			Func<IEnumerable<MemberInfo>, IEnumerable<MemberInfo>> filter, LuaMemberAccess module)
		{
			MethodInfo[] extensions;
			lock (currentTypeLock)
				extensions = owner.genericExtensionMethods.ToArray();

			foreach (MethodInfo method in filter == null ? extensions : filter(extensions))
			{
				var first = ExtensionReceiver(method.GetParameters()[0]);
				if (first.IsArray && (!receiver.IsArray || first.GetArrayRank() != receiver.GetArrayRank()))
					continue;
				if (first.IsConstructedGenericType && first.GetGenericTypeDefinition() != receiver.GetGenericTypeDefinition())
					continue;
				if (LuaMemberAccess.CanAccess(method, module))
					yield return method;
			}
		}

		#endregion

		#region -- AddType, MakeGenericType, ... --------------------------------------

		private void SetNamespace()
		{
			// to the root
			var c = this;
			while (c.parent is not null && c.resolvedVersion >= 0)
			{
				c.resolvedVersion = resolvedAsNamespace;
				c = c.parent;
			}
		} // proc SetNamespace

		internal int AddType(string name, bool ignoreCase, object resolveArguments)
		{
			// is the name already inserted 
			var index = FindIndexByName(name, ignoreCase);

			// create the name
			if (index == -1)
			{
				// create the type
				index = AddType(new LuaType(this, name, 0, resolveArguments));

				// update the local index
				lock (currentTypeLock)
				{
					if (namespaceIndex == null)
						namespaceIndex = new Dictionary<string, int>();
					namespaceIndex[name] = index;
				}
			}

			else if (resolveArguments is Type exact && !exact.IsGenericTypeDefinition && GetType(index).Type != exact)
			{
				// Assemblies loaded in separate contexts may define the same full name.
				// Keep the original name binding, but use the actual CLR type for members and constraints.
				lock (currentTypeLock)
				{
					lock (knownTypes)
						if (knownTypes.TryGetValue(exact, out var existing))
							return existing;
					return AddType(new LuaType(this, name, 0, exact));
				}
			}

			// check if the current level is a namespace or generic definition
			if (resolvedVersion >= 0 && Type == null)
			{
				var childType = GetType(index).Type;
				if (childType != null)
				{
					if (!childType.IsConstructedGenericType && Type == null)
						SetNamespace();
				}
			}

			return index;
		} // func AddType

		private int FindIndexByName(string name, bool ignoreCase)
		{
			if (ReferenceEquals(this, clr) && builtinTypes.TryGetValue(name, out var builtin))
				return builtin;
			var index = -1;
			lock (currentTypeLock)
			{
				if (namespaceIndex != null)
				{
					if (!namespaceIndex.TryGetValue(name, out index))
					{
						if (ignoreCase)
						{
							foreach (var k in namespaceIndex)
							{
								if (String.Compare(name, k.Key, StringComparison.OrdinalIgnoreCase) == 0)
								{
									index = k.Value;
									break;
								}
							}
						}
						else
							index = -1;
					}
				}
			}
			return index;
		} // func FindIndexByName

		private Type MakeGenericClrType(LuaType[] genericArguments, bool throwException)
		{
			// get the type definition
			var genericTypeDefinitionString = fullName + "`" + genericArguments.Length.ToString(CultureInfo.InvariantCulture);
			var genericTypeDefinition = typeResolver.GetType(genericTypeDefinitionString);
			if (genericTypeDefinition == null)
			{
				if (throwException)
					throw new ArgumentException(String.Format(Properties.Resources.rsParseUnknownType, genericTypeDefinitionString));
				else
					return null;
			}

			var genericClrArguments = new Type[genericArguments.Length];

			for (var i = 0; i < genericClrArguments.Length; i++)
			{
				var t = genericArguments[i].Type;
				if (t == null)
				{
					if (throwException)
						throw new ArgumentException(String.Format(Properties.Resources.rsParseUnknownType, "<" + i.ToString() + ">" + genericArguments[i].FullName));
					else
						return null;
				}
				genericClrArguments[i] = t;
			}

			return genericTypeDefinition.MakeGenericType(genericClrArguments);
		} // func MakeGenericClrType

		/// <summary>Get the generic type</summary>
		/// <param name="arguments">Arguments for the generic type</param>
		/// <param name="throwException"></param>
		/// <returns>Created type.</returns>
		public LuaType MakeGenericLuaType(LuaType[] arguments, bool throwException = true)
			=> GetType(AddType("[" + String.Join(",", from c in arguments select c.FullName) + "]", false, MakeGenericClrType(arguments, throwException)));

		private Type MakeArrayClrType(int rank)
			=> rank == 1 ? Type.MakeArrayType() : Type.MakeArrayType(rank);

		/// <summary></summary>
		/// <param name="rank"></param>
		/// <param name="throwException"></param>
		/// <returns></returns>
		public LuaType MakeArrayLuaType(int rank = 1, bool throwException = true)
		{
			if (Type == null)
			{
				if (throwException)
					throw new ArgumentException(String.Format(Properties.Resources.rsParseUnknownType, FullName));
				else
					return null;
			}
			else
				return GetType(AddType("[]", false, rank));
		} // func MakeArrayLuaType

		#endregion

		#region -- EnumerateMembers ---------------------------------------------------

		private static bool IsCallableMethod(MethodBase methodInfo, bool searchStatic, LuaMemberAccess module)
			=> methodInfo != null && (methodInfo.CallingConvention & CallingConventions.VarArgs) == 0 && methodInfo.IsStatic == searchStatic && LuaMemberAccess.CanAccess(methodInfo, module);

		private static bool IsCallableField(FieldInfo fieldInfo, bool searchStatic, LuaMemberAccess module)
			=> fieldInfo.IsStatic == searchStatic && LuaMemberAccess.CanAccess(fieldInfo, module);

		private IEnumerable<T> EnumerateMembers<T>(bool searchStatic, Func<IEnumerable<MemberInfo>, IEnumerable<MemberInfo>> getDeclaredMembers, LuaMemberAccess module)
				where T : MemberInfo
		{
			var typeInfo = type.GetTypeInfo();
			foreach (var c in (getDeclaredMembers == null ? typeInfo.DeclaredMembers : getDeclaredMembers(typeInfo.DeclaredMembers)))
			{
				if (c is not T)
					continue;

				if (c is MethodBase mi && !IsCallableMethod(mi, searchStatic, module))
					continue;
				else if (c is PropertyInfo pi && !IsCallableMethod(pi.GetMethod, searchStatic, module) && !IsCallableMethod(pi.SetMethod, searchStatic, module))
					continue;
				else if (c is FieldInfo fi && !IsCallableField(fi, searchStatic, module))
					continue;
				else if (c is EventInfo ev && !IsCallableMethod(ev.AddMethod, searchStatic, module))
					continue;
				else if (c is TypeInfo ti && !LuaMemberAccess.CanAccess(ti, module))
					continue;

				yield return (T)c;
			}
		} // func EnumerateMembers

		private IEnumerable<T> EnumerateMembers<T>(List<Type> enumeratedTypes, LuaMethodEnumerate searchType, Func<IEnumerable<MemberInfo>, IEnumerable<MemberInfo>> getDeclaredMembers, LuaMemberAccess module, bool extensionsOnly = false)
			where T : MemberInfo
		{
			if (type == null || enumeratedTypes.IndexOf(type) >= 0)
				yield break;

			// avoid re-enum
			enumeratedTypes.Add(type);

			// Access is checked on individual declarations before falling back to the base type.
			if (!extensionsOnly)
			{
				foreach (var c in EnumerateMembers<T>(searchType == LuaMethodEnumerate.Static, getDeclaredMembers, module))
					yield return c;
			}

			// Do we look for methods
			if (typeof(T).GetTypeInfo().IsAssignableFrom(typeof(MethodInfo).GetTypeInfo()))
			{
				// Enum extensions
				if (extensionMethods != null)
				{
					MemberInfo[] copyOfExtensionMethods;
					lock (currentTypeLock)
						copyOfExtensionMethods = extensionMethods.ToArray();

					foreach (var mi in (getDeclaredMembers == null ? copyOfExtensionMethods : getDeclaredMembers(copyOfExtensionMethods)))
						if (LuaMemberAccess.CanAccess(mi, module))
							yield return (T)mi;
				}

				if (searchType != LuaMethodEnumerate.Static)
				{
					if (type.IsConstructedGenericType && parent?.genericExtensionMethods != null)
						foreach (var method in GenericExtensions(parent, type, getDeclaredMembers, module))
							yield return (T)(MemberInfo)method;

					if (enumeratedTypes.Count == 1 && clr.genericExtensionMethods != null)
						foreach (var method in GenericExtensions(clr, type, getDeclaredMembers, module))
							yield return (T)(MemberInfo)method;

					// C# 14 allows strings as receivers of registered ReadOnlySpan<char> extensions.
					if (type == typeof(string))
					{
						var span = GetType(typeof(ReadOnlySpan<char>));
						foreach (var method in span.EnumerateMembers<T>(enumeratedTypes, searchType, getDeclaredMembers, module, extensionsOnly: true))
							yield return method;
					}
				}
			}

			if (extensionsOnly)
				yield break;

			// Enum base members
			if (baseType is not null)
			{
				foreach (var c in baseType.EnumerateMembers<T>(enumeratedTypes, searchType, getDeclaredMembers, module))
					yield return c;
			}

			// ImplementedInterfaces includes inherited interfaces. Only an
			// interface receiver can see their declarations as well as extensions.
			if (implementedInterfaces != null && searchType != LuaMethodEnumerate.Static)
			{
				foreach (var interfaceType in implementedInterfaces.Value)
				{
					foreach (var c in interfaceType.EnumerateMembers<T>(enumeratedTypes, LuaMethodEnumerate.Typed, getDeclaredMembers, module, extensionsOnly: !type.IsInterface))
						yield return c;
				}
			}
		} // func EnumerateMembers

		/// <summary></summary>
		/// <typeparam name="T"></typeparam>
		/// <param name="searchType"></param>
		/// <param name="getDeclaredMembers"></param>
		/// <returns></returns>
		public IEnumerable<T> EnumerateMembers<T>(LuaMethodEnumerate searchType, Func<IEnumerable<MemberInfo>, IEnumerable<MemberInfo>> getDeclaredMembers = null)
			where T : MemberInfo
			=> EnumerateMembers<T>(searchType, getDeclaredMembers, null);

		internal IEnumerable<T> EnumerateMembers<T>(LuaMethodEnumerate searchType, Func<IEnumerable<MemberInfo>, IEnumerable<MemberInfo>> getDeclaredMembers, LuaMemberAccess module)
			where T : MemberInfo
		{
			var enumeratedTyped = new List<Type>();
			return EnumerateMembers<T>(enumeratedTyped, searchType, getDeclaredMembers, module);
		} // func EnumerateMembers

		/// <summary></summary>
		/// <typeparam name="T"></typeparam>
		/// <param name="memberName"></param>
		/// <param name="ignoreCase"></param>
		/// <param name="searchType"></param>
		/// <returns></returns>
		public IEnumerable<T> EnumerateMembers<T>(LuaMethodEnumerate searchType, string memberName, bool ignoreCase)
			where T : MemberInfo
			=> EnumerateMembers<T>(searchType, memberName, ignoreCase, null);

		internal IEnumerable<T> EnumerateMembers<T>(LuaMethodEnumerate searchType, string memberName, bool ignoreCase, LuaMemberAccess module)
			where T : MemberInfo
		{
			var enumeratedTyped = new List<Type>();
			var stringComparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			return EnumerateMembers<T>(enumeratedTyped, searchType, declaredMembers => declaredMembers.Where(c => String.Compare(c.Name, memberName, stringComparison) == 0), module);
		} // func EnumerateMembers

		#endregion

		#region -- Properties ---------------------------------------------------------

		/// <summary>Name of the LuaType</summary>
		public string Name { get { return name; } }
		/// <summary>FullName of the Clr-Type</summary>
		public string FullName => fullName;

		/// <summary>Alias name</summary>
		public string AliasName => aliasName;
		/// <summary>Returns the alias or if it is <c>null</c> the full name</summary>
		public string AliasOrFullName => aliasName ?? fullName;

		/// <summary>Type that is represented by the LuaType</summary>
		public Type Type
		{
			get
			{
				lock (currentTypeLock)
				{
					if (type == null)  // no type found
						ResolveType();
					return type;
				}
			}
		} // prop Type

		/// <summary>Is the LuaType only a namespace at the time.</summary>
		public bool IsNamespace => resolvedVersion == resolvedAsNamespace || type == null && resolvedVersion >= 0;

		/// <summary>Parent type</summary>
		public LuaType Parent => parent;

		#endregion

		// -- Static ----------------------------------------------------------

		#region -- class AssemblyCacheList --------------------------------------------

		private sealed class AssemblyCacheList : IEnumerable<Assembly>, ILuaTypeResolver
		{
			#region -- CacheItem ------------------------------------------------------

			private class CacheItem
			{
				private readonly AssemblyName assemblyName;
				public Assembly assembly = null;    // Reference to the loaded assembly
				public Assembly reflected = null;   // Reflected assembly
				public CacheItem next = null;       // Next item
				public CacheItem prev = null;       // Prev item

				public CacheItem(AssemblyName assemblyName)
				{
					this.assemblyName = assemblyName;
				} // ctor

				public override string ToString()
					=> assemblyName.Name;

				public AssemblyName Name => assemblyName;
			} // class AssemblyCacheItem

			#endregion

			#region -- AssemblyCacheEnumerator ----------------------------------------

			private sealed class AssemblyCacheEnumerator : IEnumerator<Assembly>
			{
				private readonly AssemblyCacheList owner;
				private Assembly currentAssembly = null;
				private CacheItem current = null;

				public AssemblyCacheEnumerator(AssemblyCacheList owner)
				{
					this.owner = owner;
					Reset();
				} // ctor

				public void Dispose()
				{
				} // proc Dispose

				public bool MoveNext()
				{
					if (current == null)
						current = owner.first;
					else
						current = current.next;

					Retry:
					if (current == null)
						return false;
					else
					{
						lock (current)
						{
							currentAssembly = current.assembly ?? current.reflected;

							if (currentAssembly == null && LookupReferencedAssemblies)
							{
								try
								{
#if NETCOREAPP1_0_OR_GREATER
									if (UseUnsafeLookup)
									{
										currentAssembly =
											current.reflected =
											Assembly.UnsafeLoadFrom(current.Name.FullName);
									}
									else
									{
										currentAssembly =
											current.reflected =
											Assembly.Load(current.Name.FullName);
									}
#else
									currentAssembly =
										current.reflected =
										Assembly.ReflectionOnlyLoad(current.Name.FullName);
#endif
								}
								catch
								{
									// current reflect load failed, try next
									var t = current;
									current = current.next;
									owner.RemoveAssembly(t);

									goto Retry;
								}
							}

							return currentAssembly != null;
						}
					}
				} // func MoveNext

				public void Reset()
				{
					currentAssembly = null;
					current = null;
				} // proc Reset

				public Assembly Current { get { return currentAssembly; } }
				object System.Collections.IEnumerator.Current { get { return Current; } }
			} // class AssemblyCacheEnumerator

			#endregion

			private readonly Dictionary<string, CacheItem> cache = new Dictionary<string, CacheItem>(StringComparer.OrdinalIgnoreCase);
			private CacheItem first = null;
			private CacheItem lastLoaded = null;
			private CacheItem lastReflected = null;

			private int assemblyCount = 0;

			public AssemblyCacheList()
			{
				var assemblyName = typeof(string).GetTypeInfo().Assembly.GetName(); // mscorlib is always first
				cache[assemblyName.Name] =
					first =
					lastReflected =
					lastLoaded = new CacheItem(assemblyName);
			} // ctor

			public void Refresh()
			{
				lock (this)
				{
					var assemblies = AppDomain.CurrentDomain.GetAssemblies();

					if (assemblyCount < assemblies.Length) // New assemblies loaded 
					{
						for (var i = assemblyCount; i < assemblies.Length; i++) // add the new assemblies
						{
							var asm = assemblies[i];

							// check if the assembly is in the list, if not create the item
							var assemblyName = asm.GetName();
							if (!cache.TryGetValue(assemblyName.Name, out var item))
								item = AddCacheItem(assemblyName, true);
							else if (lastLoaded != item)
							{
								// Remove item
								RemoveAssembly(item);

								InsertLoaded(item);
							}

							UpdateLoadedAssembly(item, asm);
						}

						// Update the assembly count
						assemblyCount = assemblies.Length;
					}
				}
			} // proc Refresh

			private void UpdateLoadedAssembly(CacheItem item, Assembly assembly)
			{
				if (item.assembly == assembly)
					return;

				// update the assembly
				lock (item)
				{
					item.assembly = assembly;
					item.reflected = null;
				}

				// add direct referenced assemblies
				foreach (var r in assembly.GetReferencedAssemblies())
				{
					if (!cache.ContainsKey(r.Name))
						AddCacheItem(r, false);
				}
			} // proc UpdateLoadedAssembly

			private CacheItem AddCacheItem(AssemblyName assemblyName, bool isLastLoaded)
			{
				lock (this)
				{
					var n = new CacheItem(assemblyName);

					// add the item to the list
					if (isLastLoaded)
						InsertLoaded(n);
					else
					{
						n.prev = lastReflected;
						if (lastReflected != null)
						{
							lastReflected.next = n;
						}
						lastReflected = n;
					}

					// add the item to the cache
					cache[assemblyName.Name] = n;

					return n;
				}
			} // proc AddCacheItem

			private void InsertLoaded(CacheItem n)
			{
				// Insert after last loaded
				var after = lastLoaded.next;

				n.prev = lastLoaded;
				n.next = after;

				lastLoaded.next = n;
				lastLoaded = n;

				if (after != null)
					after.prev = n;
				else
					lastReflected = lastLoaded;
			} // proc InsertLoaded

			private void RemoveAssembly(CacheItem item)
			{
				lock (this)
				{
					if (item.prev != null)
						item.prev.next = item.next;
					if (item.next == null)
						lastReflected = item.prev;
					else
						item.next.prev = item.prev;

					item.next = null;
					item.prev = null;
				}
			} // proc RemoveAssembly

			Type ILuaTypeResolver.GetType(string sTypeName)
			{
				foreach (var asm in this)
				{
					// Search the type in the assembly
					var t = asm.GetType(sTypeName, false);

					if (t != null)
					{
						// the type is reflected, load the assembly and get the type
						if (asm.ReflectionOnly)
							t = Type.GetType(t.AssemblyQualifiedName);

						if (t != null)
							return t;
					}
				}
				return null;
			} // func ILuaTypeResolver.GetType

			public IEnumerator<Assembly> GetEnumerator()
				=> new AssemblyCacheEnumerator(this);

			System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
				=> new AssemblyCacheEnumerator(this);

			/// <summary>Number of loaded assemblies</summary>
			public int AssemblyCount => assemblyCount;
			int ILuaTypeResolver.Version => assemblyCount;
		} // class AssemblyCacheList

		#endregion

		private static readonly LuaType clr = new LuaType();                 // root type

		private static readonly List<LuaType> types = new List<LuaType>();   // SubItems of this type
		private static readonly Dictionary<Type, int> knownTypes = new Dictionary<Type, int>(); // index for well known types
		private static readonly Dictionary<string, int> knownTypeStrings = new Dictionary<string, int>(); // index for well known types

		// Keep CLR root names independent of user-defined annotation aliases.
		private static readonly Dictionary<string, int> builtinTypes = new(StringComparer.Ordinal);

		internal static LuaType GetBuiltinType(string name)
			=> builtinTypes.TryGetValue(name, out var index) ? GetType(index) : null;

		private static ILuaTypeResolver typeResolver;

		static LuaType()
		{
			LookupReferencedAssemblies = false; // speed up LuaType static creation
			typeResolver = DefaultResolver;

			void RegisterBuiltin(string name, Type type)
			{
				RegisterTypeAlias(name, type);
				builtinTypes.Add(name, knownTypeStrings[name]);
			}

			// Register basic types
			RegisterBuiltin("byte", typeof(byte));
			RegisterBuiltin("sbyte", typeof(sbyte));
			RegisterBuiltin("short", typeof(short));
			RegisterBuiltin("ushort", typeof(ushort));
			RegisterBuiltin("int", typeof(int));
			RegisterBuiltin("uint", typeof(uint));
			RegisterBuiltin("nint", typeof(IntPtr));
			RegisterBuiltin("nuint", typeof(UIntPtr));
			RegisterBuiltin("long", typeof(long));
			RegisterBuiltin("ulong", typeof(ulong));
			RegisterBuiltin("float", typeof(float));
			RegisterBuiltin("double", typeof(double));
			RegisterBuiltin("decimal", typeof(decimal));
			RegisterBuiltin("char", typeof(char));
			RegisterBuiltin("string", typeof(string));
			RegisterBuiltin("bool", typeof(bool));
			RegisterBuiltin("delegate", typeof(Delegate));
			RegisterBuiltin("object", typeof(object));
			builtinTypes.Add("dynamic", builtinTypes["object"]); // Keep object as the display name.
			RegisterBuiltin("void", typeof(void));

			RegisterTypeAlias("datetime", typeof(DateTime));
			RegisterTypeAlias("type", typeof(Type));
			RegisterTypeAlias("thread", typeof(LuaThread));
			RegisterTypeAlias("luatype", typeof(LuaType));
			RegisterTypeAlias("table", typeof(LuaTable));
			RegisterTypeAlias("result", typeof(LuaResult));

			RegisterTypeExtension(typeof(LuaLibraryString));

			// add these methods as extensions
			RegisterMethodExtension(typeof(string), typeof(string), nameof(String.Format));
			RegisterMethodExtension(typeof(string), typeof(string), nameof(String.Join));

			// add linq extensions
			RegisterTypeExtension(typeof(Enumerable));

			LookupReferencedAssemblies = true;
		} // /sctor

		#region -- Operator -----------------------------------------------------------

		/// <summary>implicit convert to type</summary>
		/// <param name="type">lua-type that should convert.</param>
		/// <returns>clr-type</returns>
		public static implicit operator Type(LuaType type)
			=> type?.Type;

		
		/// <summary>
		/// 
		/// </summary>
		/// <param name="clrType"></param>
		/// <param name="type"></param>
		/// <returns></returns>
		public static bool operator ==(LuaType type, Type clrType)
			=> type?.Type == clrType;

		/// <summary>
		/// 
		/// </summary>
		/// <param name="lhs"></param>
		/// <param name="rhs"></param>
		/// <returns></returns>
		public static bool operator ==(LuaType lhs, LuaType rhs)
			=> Object.ReferenceEquals(lhs, rhs);

		/// <summary>
		/// 
		/// </summary>
		/// <param name="lhs"></param>
		/// <param name="rhs"></param>
		/// <returns></returns>
		public static bool operator !=(LuaType lhs, LuaType rhs) => !(lhs == rhs);

		/// <summary>
		/// 
		/// </summary>
		/// <param name="clrType"></param>
		/// <param name="type"></param>
		/// <returns></returns>
		public static bool operator !=(LuaType type, Type clrType)
			=> type?.Type != clrType;
		#endregion

		#region -- AddType ------------------------------------------------------------

		private static int AddType(LuaType type)
		{
			int index;

			lock (types)
			{
				// add the type
				index = types.Count;
				types.Add(type);
			}

			// try resolve the type
			type.ResolveType();

			return index;
		} // proc Add

		private static int GetTypeIndex(LuaType type)
		{
			lock (types)
			{
				var index = types.IndexOf(type);
#if DEBUG
				if (index == -1)
					throw new InvalidOperationException();
#endif
				return index;
			}
		} // func GetTypeIndex

		#endregion

		#region -- GetType ------------------------------------------------------------

		internal static LuaType GetType(int index)
		{
			lock (types)
				return types[index];
		} // func GetType

		private static Exception TypeParseException(int offset, string fullName, string expected)
			=> new FormatException(String.Format(Properties.Resources.rsTypeParseError, fullName, offset >= fullName.Length ? "eof" : fullName.Substring(offset, 1), offset, expected));

		private static LuaType GetTypeGenericArgument(ref int offset, string fullName, bool ignoreCase)
		{
			var startAt = offset;
			var bracketCount = 0;

			while (offset < fullName.Length)
			{
				var c = fullName[offset];
				if (bracketCount == 0 && (c == ',' || c == ']'))
				{
					if (fullName[startAt] == '[')
						return GetType(fullName.Substring(startAt + 1, offset - startAt - 2), ignoreCase, true);
					else
						return GetType(fullName.Substring(startAt, offset - startAt), ignoreCase, true);
				}
				else if (c == '[')
					bracketCount++;
				else if (c == ']')
					bracketCount--;

				offset++;
			}

			throw TypeParseException(offset, fullName, ",");
		} // func GetTypeGenericArgument

		private static LuaType GetType(LuaType current, int offset, string fullName, bool ignoreCase, Type type)
		{
			if (fullName.Length <= offset)
				throw TypeParseException(offset, fullName, "part");

			if (fullName[offset] == '[') // array or generic definition
			{
				offset++;
				if (fullName.Length <= offset)
					throw TypeParseException(offset, fullName, "array|generic");
				else if (fullName[offset] == ',' || fullName[offset] == ']') // array
				{
					#region -- array --
					// count the number of dimension
					var startAt = offset - 1;
					var rank = 1;
					while (fullName[offset] == ',')
					{
						rank++;
						offset++;
					}
					if (fullName[offset] == ']')
					{
						offset++;

						// more array definition might follow
						var lastElement = fullName.Length <= offset;
						var luaType = GetType(current.AddType(fullName.Substring(startAt, offset - startAt), false, rank));
						if (lastElement)
							return luaType;
						else
							return GetType(luaType, offset, fullName, false, null);
					}
					else
						throw TypeParseException(offset, fullName, "]");
					#endregion
				}
				else // generic definition
				{
					#region -- generic --
					// collect generic arguments
					var genericArguments = new List<LuaType>();
					var sbTypeName = new StringBuilder("[");
					do
					{
						var arg = GetTypeGenericArgument(ref offset, fullName, ignoreCase);

						// build name
						if (genericArguments.Count > 0)
							sbTypeName.Append(',');
						// Match MakeGenericLuaType so typed locals share registered extensions.
						sbTypeName.Append(arg.FullName);

						// collect
						genericArguments.Add(arg);

						// check position
						if (offset >= fullName.Length) // eof of type
							throw TypeParseException(offset, fullName, "]");
						else if (fullName[offset] == ',') // next argument
							offset++;
						else if (fullName[offset] == ']') // check array
						{
							offset++;
							break;
						}
						else
							throw TypeParseException(offset, fullName, "]");

					} while (true);

					sbTypeName.Append(']');

					// is a array following
					var lastElement = fullName.Length <= offset;

					// create the generic type
					var luaType = GetType(current.AddType(sbTypeName.ToString(), false, !lastElement || type == null ? (object)genericArguments.ToArray() : type));

					if (lastElement)
						return luaType;
					else
						return GetType(luaType, offset, fullName, ignoreCase, type);

					#endregion
				}
			}
			else // type or namespace
			{
				#region -- type, namespace --
				// get the current part of the name
				var nextOffset = fullName.IndexOfAny(new char[] { '.', '+', '[', ',' }, offset);
				var currentPart = nextOffset == -1 ? fullName.Substring(offset) : fullName.Substring(offset, nextOffset - offset);

				// if this is a generic type definition remove `n
				var genericMarker = currentPart.IndexOf('`');
				if (genericMarker > 0)
					currentPart = currentPart.Substring(0, genericMarker);

				if (nextOffset == -1) // last element of the chain
				{
					return GetType(current.AddType(currentPart, ignoreCase, type));
				}
				else if (fullName[nextOffset] == '[') // array or generic
				{
					if (fullName.Length == nextOffset + 1)
						throw TypeParseException(offset, fullName, "array|generic");
					else if (fullName[nextOffset + 1] == '[') // generic
					{
						return GetType(GetType(current.AddType(currentPart, ignoreCase, null)), nextOffset, fullName, ignoreCase, type);
					}
					else // array
					{
						var index = type == null ? current.AddType(currentPart, ignoreCase, null) :
							current.AddType(currentPart, ignoreCase, type.GetElementType());

						return GetType(GetType(index), nextOffset, fullName, ignoreCase, type);
					}
				}
				else // Sub-Class or namespace
				{
					return GetType(GetType(current.AddType(currentPart, ignoreCase, null)), nextOffset + 1, fullName, ignoreCase, type);
				}
				#endregion
			}
		} // func GetType

		/// <summary>Creates or looks up the LuaType for a clr-type.</summary>
		/// <param name="type">clr-type, that should wrapped.</param>
		/// <returns>Wrapped Type</returns>
		public static LuaType GetType(Type type)
		{
			if (type == null)
				return clr;

			// is this type well known
			lock (knownTypes)
			{
				if (knownTypes.TryGetValue(type, out var index))
					return GetType(index);
			}

			// the type is unknown parse the information
			var fullName = type.FullName;
			if (fullName == null)
			{
				if (type.IsConstructedGenericType)
				{
					fullName = type.Namespace + "." + type.Name;
					type = null;
				}
				else
					throw new ArgumentNullException(nameof(type), String.Format(Properties.Resources.rsTypeInvalidType, type.Name));
			}

			return GetType(clr, 0, fullName, false, type);
		} // func GetType

		/// <summary>Creates or looks up the LuaType for a clr-type.</summary>
		/// <param name="typeName">Full path to the type (clr-name).</param>
		/// <param name="ignoreCase"></param>
		/// <param name="lateAllowed">Must the type exist or it is possible to bound the type later.</param>
		/// <returns>Wrapped Type, is lLate is <c>false</c> also <c>null</c> is possible.</returns>
		public static LuaType GetType(string typeName, bool ignoreCase = false, bool lateAllowed = true)
		{
			// remove all stuff, that is not used
			StringBuilder sb = null;
			var bracketCount = 0;
			for (var i = 0; i < typeName.Length; i++)
			{
				var c = typeName[i];

				// escape counter
				if (c == '[')
					bracketCount++;
				else if (c == ']')
					bracketCount--;

				// white space delete
				if (Char.IsWhiteSpace(c))
				{
					if (sb == null)
						sb = new StringBuilder(typeName, 0, i, typeName.Length);
				}
				else if (bracketCount == 0 && c == ',') // cut assembly name
				{
					if (sb == null)
						typeName = typeName.Substring(0, i);
					break;
				}
				else if (sb != null)
					sb.Append(c);
			}
			if (sb != null)
				typeName = sb.ToString();

			// search the type in the cache
			// create the lua type
			var luaType = GetCachedType(typeName) ?? GetType(clr, 0, typeName, ignoreCase, null);

			// Test the result
			if (lateAllowed)
				return luaType;
			else if (luaType.Type is not null)
				return luaType;
			else
				return null;
		} // func GetType

		/// <summary>Lookup for a well known type.</summary>
		/// <param name="typeName">Name of the type (in neolua style)</param>
		/// <returns></returns>
		internal static LuaType GetCachedType(string typeName)
		{
			lock (knownTypes)
			{
				return knownTypeStrings.TryGetValue(typeName, out var index)
					? GetType(index)
					: null;
			}
		} // func GetCachedType

		#endregion

		#region -- RegisterTypeAlias --------------------------------------------------

		/// <summary>Register a new type alias.</summary>
		/// <param name="aliasName">Name of the type alias. It should be a identifier.</param>
		/// <param name="type">Type of the alias</param>
		public static void RegisterTypeAlias(string aliasName, Type type)
		{
			if (aliasName.IndexOfAny(new char[] { '.', '+', ' ', '[', ']', ',' }) >= 0)
				throw new ArgumentException(String.Format(Properties.Resources.rsTypeAliasInvalidName, aliasName));

			lock (knownTypes)
			{
				var luaType = GetType(type);
				if (knownTypeStrings.TryGetValue(aliasName, out var oldAliasIndex))
				{
					var oldType = GetType(oldAliasIndex);
					if (oldType != luaType)
						oldType.aliasName = null;
				}
				luaType.aliasName = aliasName;
				knownTypeStrings[aliasName] = GetTypeIndex(luaType);
			}
		} // proc RegisterTypeAlias

		/// <summary>Registers a type extension.</summary>
		/// <param name="type"></param>
		public static void RegisterTypeExtension(Type type)
		{
			var typeInfo = type.GetTypeInfo();
			if (typeInfo.IsSealed && typeInfo.IsAbstract)
			{
				foreach (var method in typeInfo.DeclaredMethods)
				{
					if (method.IsDefined(typeof(ExtensionAttribute), false) && method.GetParameters() is { Length: > 0 } parameters)
						RegisterMethodExtension(method, parameters[0]);
				}
			}
			else
				throw new ArgumentException(String.Format(Properties.Resources.rsTypeExtentionInvalidType, type.Name));
		} // proc RegisterTypeExtension

		/// <summary>Registers a single extension method.</summary>
		/// <param name="mi">Method</param>
		public static void RegisterMethodExtension(MethodInfo mi)
		{
			var parameterInfo = mi?.GetParameters();
			if (parameterInfo == null || parameterInfo.Length == 0)
				throw new ArgumentNullException();

			RegisterMethodExtension(mi, parameterInfo[0]);
		} // proc RegisterMethodExtension

		// Lookup uses the value type of a readonly receiver. The original signature
		// still controls argument passing. Writable references need an explicit ref.
		internal static Type ExtensionReceiver(ParameterInfo parameter)
			=> parameter.ParameterType.IsByRef && !LuaEmit.RequiresReference(parameter)
				? parameter.ParameterType.GetElementType() : parameter.ParameterType;

		private static void RegisterMethodExtension(MethodInfo method, ParameterInfo parameter)
		{
			var receiver = ExtensionReceiver(parameter);
			ExtensionOwner(receiver)?.RegisterExtension(method, receiver.ContainsGenericParameters);
		}

		/// <summary></summary>
		/// <param name="typeToExtent"></param>
		/// <param name="type"></param>
		/// <param name="methodName"></param>
		public static void RegisterMethodExtension(Type typeToExtent, Type type, string methodName)
		{
			var luaTypeToExtent = GetType(typeToExtent);
			var typeInfo = type.GetTypeInfo();
			foreach (var mi in typeInfo.DeclaredMethods.Where(c => c.IsStatic && c.Name == methodName))
			{
				var parameters = mi.GetParameters();
				if (parameters.Length > 0 && ExtensionReceiver(parameters[0]) == typeToExtent)
					luaTypeToExtent.RegisterExtension(mi, false);
			}
		} // proc RegisterMethodExtension

		#endregion

		/// <summary>Root for all clr-types.</summary>
		public static LuaType Clr => clr;
		/// <summary>Resolver for types.</summary>
		public static ILuaTypeResolver Resolver { get => typeResolver; set => typeResolver = value; }

		/// <summary>Default resolver.</summary>
		public static ILuaTypeResolver DefaultResolver { get; } = new AssemblyCacheList();
		/// <summary>Should the type resolve also scan references assemblies (default is true).</summary>
		public static bool LookupReferencedAssemblies { get; set; }
		/// <summary>Should assemblies be loaded in an unsafe manner.<br/>
		/// False by default, set it to true to speed up loading at the cost of safety. <br/>
		/// Only has an effect if <see cref="LookupReferencedAssemblies"/> is true. <br/>
		/// When this property is true assemblies are loaded through <see cref="Assembly.UnsafeLoadFrom"/> 
		/// instead of <see cref="Assembly.Load(string)"/>.<br/>
		/// This option is only used in .net core apps.
		/// </summary>
		public static bool UseUnsafeLookup { get; set; } = false;
	} // class LuaType

	#endregion

	#region -- interface ILuaMethod ---------------------------------------------------

	/// <summary></summary>
	public interface ILuaMethod
	{
		/// <summary>Name of the member.</summary>
		string Name { get; }
		/// <summary>Type that is the owner of the member list</summary>
		Type Type { get; }
		/// <summary>Instance, that belongs to the member.</summary>
		object Instance { get; }
		/// <summary>Is the first parameter a self parameter.</summary>
		bool IsMemberCall { get; }
		/// <summary>Is this an extension method.</summary>
		bool IsExtension { get; }
	} // interface ILuaMethod

	#endregion

	#region -- class LuaMethod --------------------------------------------------------

	/// <summary>Represents overloaded members.</summary>
	public sealed class LuaMethod : ILuaMethod, IDynamicMetaObjectProvider
	{
		#region -- class LuaMethodMetaObject ------------------------------------------

		private class LuaMethodMetaObject : DynamicMetaObject
		{
			public LuaMethodMetaObject(Expression expression, LuaMethod value)
				: base(expression, BindingRestrictions.Empty, value)
			{
			} // ctor

			public override DynamicMetaObject BindGetIndex(GetIndexBinder binder, DynamicMetaObject[] indexes)
				=> binder is Lua.LuaGetIndexBinder
					? LuaOverloadedMethod.BindGenericArguments(this, binder, indexes)
					: base.BindGetIndex(binder, indexes);

			public override DynamicMetaObject BindInvoke(InvokeBinder binder, DynamicMetaObject[] args)
				=> BindCall(this, binder, args);

			public override DynamicMetaObject BindConvert(ConvertBinder binder)
			{
				if (typeof(Delegate).GetTypeInfo().IsAssignableFrom(binder.Type.GetTypeInfo())) // we expect a delegate
				{
					var val = (LuaMethod)Value;
					return CreateDelegate(Expression, val, binder.Type, val.method, binder.ReturnType);
				}
				else if (typeof(MethodInfo).GetTypeInfo().IsAssignableFrom(binder.Type.GetTypeInfo()))
				{
					return new DynamicMetaObject(
						Expression.Property(Lua.EnsureType(Expression, typeof(LuaMethod)), Lua.MethodMethodPropertyInfo),
						BindingRestrictions.GetTypeRestriction(Expression, typeof(LuaMethod))
					);
				}
				else if (typeof(Type).GetTypeInfo().IsAssignableFrom(binder.Type.GetTypeInfo()))
				{
					return ConvertToType(Expression, binder.ReturnType);
				}
				else
					return base.BindConvert(binder);
			} // func BindConvert
		} // class LuaMethodMetaObject

		#endregion

		private readonly object instance;
		private readonly Type instanceTargetType;
		internal bool Open { get; init; }
		private readonly bool isMemberCall;
		private readonly MethodInfo method;

		#region -- Ctor/Dtor -----------------------------------------------------------

		/// <summary></summary>
		/// <param name="instance"></param>
		/// <param name="method"></param>
		/// <param name="isMemberCall"></param>
		/// <param name="instanceTargetType"></param>
		public LuaMethod(object instance, MethodInfo method, bool isMemberCall = false, Type instanceTargetType = null)
		{
			this.instance = instance;
			this.instanceTargetType = instanceTargetType;
			this.method = method ?? throw new ArgumentNullException(nameof(method));
			Open = instance == null && !method.IsStatic;
			this.isMemberCall = isMemberCall;
		} // ctor

		DynamicMetaObject IDynamicMetaObjectProvider.GetMetaObject(Expression parameter)
			=> new LuaMethodMetaObject(parameter, this);

		#endregion

		/// <summary></summary>
		/// <returns></returns>
		public override string ToString()
			=> method.ToString();

		/// <summary>Creates a delegate from the method</summary>
		/// <param name="typeDelegate"></param>
		/// <returns></returns>
		public Delegate CreateDelegate(Type typeDelegate)
			=> Parser.CreateDelegate(instance, method, typeDelegate);

		/// <summary>Name of the member.</summary>
		public string Name => method.Name;
		/// <summary>Type that is the owner of the member list</summary>
		public Type Type => instanceTargetType ?? method.DeclaringType;
		/// <summary>Instance, that belongs to the member.</summary>
		public object Instance => instance;
		/// <summary>Use self parameter</summary>
		public bool IsMemberCall => isMemberCall;
		/// <summary>Access to the method.</summary>
		public MethodInfo Method => method;
		/// <summary>Delegate of the Method</summary>
		public Delegate Delegate => Parser.CreateDelegate(instance, Method);
		/// <summary>Is this an extension method.</summary>
		public bool IsExtension => instanceTargetType is not null;

		// -- Static ----------------------------------------------------------

		internal static bool IsOpen(ILuaMethod method)
			=> method is LuaMethod { Open: true } or LuaOverloadedMethod { Open: true };

		// Static functions can also have a different owner (e.g. Lua library
		// aliases), so an absent Instance or IsExtension alone is not enough.
		internal static Expression OpenExpression(Type owner, MethodInfo first, MethodInfo[] group = null)
			=> group == null
				? Expression.Call(typeof(LuaMethod), nameof(OpenSingle), null, Expression.Constant(owner, typeof(Type)),
					Expression.Constant(first, typeof(MethodInfo)))
				: Expression.Call(typeof(LuaMethod), nameof(OpenGroup), null, Expression.Constant(owner, typeof(Type)),
					Expression.Constant(group));

		internal static LuaMethod OpenSingle(Type owner, MethodInfo method)
			=> new(null, method, instanceTargetType: owner == method.DeclaringType ? null : owner) { Open = true };

		private static LuaOverloadedMethod OpenGroup(Type owner, MethodInfo[] methods)
			=> new(null, methods, instanceTargetType: owner == methods[0].DeclaringType ? null : owner) { Open = true };

		internal static DynamicMetaObject BindCall(DynamicMetaObject target, DynamicMetaObjectBinder binder,
			DynamicMetaObject[] args, MethodInfo method = null)
		{
			var value = (ILuaMethod)target.Value;
			var call = (binder as InvokeBinder)?.CallInfo ?? new CallInfo(args.Length);
			method ??= (value as LuaMethod)?.Method;
			var resolve = method == null || method.GetParameters() is { Length: > 0 } parameters && LuaEmit.PureOut(parameters[^1]);
			var restrictions = BindInvokeRestrictions(target.Expression, value)
				.Merge(Lua.GetMethodSignatureRestriction(null, args, matchResults: resolve || method.ContainsGenericParameters || IsOpen(value)));
			DynamicMetaObject receiver;
			var receiverType = value.Instance?.GetType();
			if (IsOpen(value))
			{
				// In f(g()) the final result list supplies self as well as arguments.
				if (args.Length == 1 && args[0].Value is ILuaValues values && call.ArgumentNames.Count == 0)
				{
					var raw = Expression.Call(typeof(LuaResult), nameof(LuaResult.RawValues), null,
						Lua.EnsureType(args[0].Expression, typeof(ILuaValues)));
					args = LuaResult.RawValues(values).Select((v, i) => new DynamicMetaObject(
						Expression.ArrayIndex(raw, Expression.Constant(i)), BindingRestrictions.Empty, v)).ToArray();
				}
				if (args.Length <= call.ArgumentNames.Count || !value.Type.IsInstanceOfType(args[0].Value)
					|| args[0].LimitType.IsArray && !ClrOverload.CanConvert(args[0].LimitType, value.Type))
					return new DynamicMetaObject(Lua.ThrowExpression(
						$"Method '{value.Name}' requires a {value.Type.Name} receiver as its first argument.", binder.ReturnType), restrictions);
				receiverType = args[0].LimitType;
				receiver = GetReceiver(args[0].Expression, value.Type, args[0].Value);
				args = args[1..];
				call = new CallInfo(args.Length, call.ArgumentNames);
			}
			else
				receiver = GetReceiver(GetInstance(target.Expression), value.Type, value.Instance);

			Expression expr;
			try
			{
				var outputs = 0;
				if (resolve)
				{
					var candidates = method == null ? ((LuaOverloadedMethod)value).CallCandidates(receiverType) : new[] { method };
					method = LuaEmit.FindCall(candidates, call, args, mo => mo.LimitType, receiver != null, receiver?.LimitType, out outputs)
						?? throw new LuaEmitException(LuaEmitException.MemberNotFound, value.Type.Name, value.Name);
				}

				expr = Lua.EnsureType(LuaEmit.InvokeMethod(Lua.GetRuntime(binder), method, receiver,
					call, args, mo => mo.Expression, mo => mo.LimitType, true, (binder as ILuaBinder)?.Module, outputs),
					binder.ReturnType, forResult: true);
			}
			catch (LuaEmitException e)
			{
				expr = Lua.ThrowExpression(e.Message, binder.ReturnType);
			}
			return new DynamicMetaObject(expr, restrictions);
		}

		private static Expression GetInstance(Expression methodExpression)
			=> Expression.Property(Lua.EnsureType(methodExpression, typeof(ILuaMethod)), Lua.MethodInstancePropertyInfo);

		private static DynamicMetaObject GetReceiver(Expression instance, Type lookupType, object actual)
		{
			if (actual == null)
				return null;
			// Preserve the lookup type for generic inference, even if the actual
			// object implements several instantiations of that interface. Keep
			// value types boxed so direct and saved calls guard the same storage.
			return lookupType.IsValueType
				? new DynamicMetaObject(instance, BindingRestrictions.Empty, actual)
				: new DynamicMetaObject(Lua.EnsureType(instance, lookupType), BindingRestrictions.Empty);
		}

		internal static DynamicMetaObject CreateDelegate(Expression methodExpression, ILuaMethod methodValue, Type typeDelegate, MethodInfo miTarget, Type typeReturn)
		{
			var delegateType = typeDelegate.GetTypeInfo().BaseType == typeof(MulticastDelegate) ? typeDelegate : null;
			var create = Expression.Call(typeof(Parser), nameof(Parser.CreateDelegate), null,
				GetInstance(methodExpression), Expression.Constant(miTarget, typeof(MethodInfo)), Expression.Constant(delegateType, typeof(Type)));
			return new DynamicMetaObject(Lua.EnsureType(create, typeReturn), BindInvokeRestrictions(methodExpression, methodValue));
		} // func CreateDelegate

		internal static BindingRestrictions BindInvokeRestrictions(Expression methodExpression, ILuaMethod methodValue)
		{
			// Two selected overloads may share a name and have different permissions.
			// Modules can see different overload sets on the same receiver type.
			var sameMember = methodValue is LuaOverloadedMethod group
				? Expression.ReferenceEqual(
					Expression.Field(Expression.Convert(methodExpression, typeof(LuaOverloadedMethod)), nameof(LuaOverloadedMethod.methods)),
					Expression.Constant(group.methods))
				: methodValue is LuaMethod selected
				? Expression.Equal(
					Expression.Property(Expression.Convert(methodExpression, typeof(LuaMethod)), Lua.MethodMethodPropertyInfo),
					Expression.Constant(selected.Method, typeof(MethodInfo)))
				: Expression.Equal(
					Expression.Property(Expression.Convert(methodExpression, typeof(ILuaMethod)), Lua.MethodNamePropertyInfo),
					Expression.Constant(methodValue.Name));
			var wrapper = Expression.Convert(methodExpression, typeof(ILuaMethod));
			var sameOwner = Expression.Equal(Expression.Property(wrapper, Lua.MethodTypePropertyInfo), Expression.Constant(methodValue.Type));
			var sameMode = Expression.Equal(Expression.Call(typeof(LuaMethod), nameof(IsOpen), null, wrapper), Expression.Constant(IsOpen(methodValue)));
			var instance = GetInstance(methodExpression);
			return BindingRestrictions.GetExpressionRestriction(Expression.AndAlso(
				Expression.TypeEqual(methodExpression, methodValue.GetType()),
				Expression.AndAlso(sameOwner, Expression.AndAlso(sameMember, sameMode))))
				.Merge(methodValue.Instance == null ? BindingRestrictions.GetInstanceRestriction(instance, null)
					: BindingRestrictions.GetTypeRestriction(instance, methodValue.Instance.GetType()));
		} // func BindInvokeRestrictions

		internal static DynamicMetaObject ConvertToType(Expression methodExpression, Type typeReturn)
		{
			return new DynamicMetaObject(
				Lua.EnsureType(Expression.Property(Expression.Convert(methodExpression, typeof(ILuaMethod)), Lua.MethodTypePropertyInfo), typeReturn),
				BindingRestrictions.GetTypeRestriction(methodExpression, typeof(ILuaMethod))
			);
		} // func ConvertToType
	} // class LuaMethod

	#endregion

	#region -- class LuaOverloadedMethod ----------------------------------------------

	/// <summary>Represents overloaded members.</summary>
	public sealed class LuaOverloadedMethod : ILuaMethod, IDynamicMetaObjectProvider, IEnumerable<Delegate>
	{
		#region -- class LuaOverloadedMethodMetaObject --------------------------------

		private class LuaOverloadedMethodMetaObject : DynamicMetaObject
		{
			public LuaOverloadedMethodMetaObject(Expression expression, LuaOverloadedMethod value)
				: base(expression, BindingRestrictions.GetTypeRestriction(expression, typeof(LuaOverloadedMethod)), value)
			{
			} // ctor

			#region -- BindGetIndex ---------------------------------------------------

			private static Expression ConvertToType(DynamicMetaObject mo, int index)
			{
				if (mo.LimitType == typeof(LuaType))
					return Expression.Convert(Expression.Property(Expression.Convert(mo.Expression, typeof(LuaType)), Lua.TypeTypePropertyInfo), typeof(Type));
				else if (mo.Value is IReflectableType and not System.Type)
					return ReflectedType(mo, index + 1);
				else
					return Expression.Convert(mo.Expression, typeof(Type));
			} // func ConvertToLuaType

			public override DynamicMetaObject BindGetIndex(GetIndexBinder binder, DynamicMetaObject[] indexes)
			{
				var val = (LuaOverloadedMethod)Value;

				if (indexes.Any(c => !c.HasValue))
					return binder.Defer(indexes);

				// A transient singleton has the same indexing rules as LuaMethod.
				if ((!val.propertySelection || val.Count > 1) && indexes.Length == 1
					&& (indexes[0].LimitType == typeof(int) || indexes[0].LimitType == typeof(LuaInteger)))
				{
					// Keep a cached integer rule from accepting a transient singleton.
					var index = binder.FallbackGetIndex(this, indexes);
					return new DynamicMetaObject(index.Expression,
						index.Restrictions.Merge(LuaMethod.BindInvokeRestrictions(Expression, val)));
				}

				if (binder is Lua.LuaGetIndexBinder)
					return BindGenericArguments(this, binder, indexes);

				// check, only types are allowed
				if (indexes.Any(c => c.Value is not (LuaType or System.Type or IReflectableType)))
				{
					return new DynamicMetaObject(
						Lua.ThrowExpression(String.Format(Properties.Resources.rsClrGenericTypeExpected)),
						Lua.GetMethodSignatureRestriction(this, indexes)
					);
				}

				return new DynamicMetaObject(
					Expression.Call(
						Lua.EnsureType(Expression, typeof(LuaOverloadedMethod)),
						Lua.OverloadedMethodGetMethodMethodInfo,
						Expression.Constant(false),
						Expression.NewArrayInit(typeof(Type), indexes.Select(ConvertToType))
					),
					Lua.GetMethodSignatureRestriction(this, indexes)
				);
			} // func BindGetIndex

			#endregion

			#region -- BindInvoke -----------------------------------------------------

			public override DynamicMetaObject BindInvoke(InvokeBinder binder, DynamicMetaObject[] args)
				=> LuaMethod.BindCall(this, binder, args);

			#endregion

			#region -- BindConvert ----------------------------------------------------

			public override DynamicMetaObject BindConvert(ConvertBinder binder)
			{
				if (typeof(Delegate).GetTypeInfo().IsAssignableFrom(binder.Type.GetTypeInfo()))
				{
					// get the parameters from the invoke method
					var miInvoke = binder.Type.GetRuntimeMethods().Where(c => c.IsPublic && !c.IsStatic && c.Name == "Invoke").FirstOrDefault();
					if (miInvoke == null)
						return base.BindConvert(binder);
					else
					{
						var val = (LuaOverloadedMethod)Value;
						var parameterInfo = miInvoke.GetParameters();
						var candidates = val.methods;
						if (val.Open && parameterInfo.Length > 0)
						{
							// Only a sealed delegate parameter fixes the implementation
							// across every receiver the resulting delegate can accept.
							var receiver = parameterInfo[0].ParameterType;
							if (receiver.IsSealed && val.Type.IsAssignableFrom(receiver))
								candidates = val.CallCandidates(receiver);
							parameterInfo = parameterInfo[1..];
						}
						var member = val.Open || val.Instance != null;
						MethodInfo miTarget;
						try
						{
							miTarget = LuaEmit.FindMember(candidates, new CallInfo(parameterInfo.Length), parameterInfo,
								p => p.ParameterType, member, member ? val.Type : null);
						}
						catch (LuaEmitException e)
						{
							return new DynamicMetaObject(Lua.ThrowExpression(e.Message, binder.ReturnType), LuaMethod.BindInvokeRestrictions(Expression, val));
						}
						if (miTarget == null)
							return base.BindConvert(binder);
						return LuaMethod.CreateDelegate(Expression, val, binder.Type, miTarget, binder.ReturnType);
					}
				}
				else if (typeof(Type).GetTypeInfo().IsAssignableFrom(binder.Type.GetTypeInfo()))
					return LuaMethod.ConvertToType(Expression, binder.ReturnType);
				else
					return base.BindConvert(binder);
			} // func BindConvert

			#endregion
		} // class LuaOverloadedMethodMetaObject

		#endregion

		private readonly object instance;
		private readonly Type instanceTargetType;
		internal bool Open { get; init; }
		private readonly bool isMemberCall;
		internal readonly MethodInfo[] methods;

		// Only the CLR member binder can produce this transient group. A saved
		// method (including one in a table) keeps ordinary type selection semantics.
		private bool propertySelection { get; init; }

		internal static LuaOverloadedMethod PropertySelection(object instance, MethodInfo[] methods, Type targetType)
			=> new(instance, methods, false, methods[0].DeclaringType == targetType ? null : targetType)
				{ propertySelection = true };

		#region -- Ctor/Dtor ----------------------------------------------------------

		/// <summary></summary>
		/// <param name="instance"></param>
		/// <param name="methods"></param>
		/// <param name="isMemberCall"></param>
		/// <param name="instanceTargetType"></param>
		public LuaOverloadedMethod(object instance, MethodInfo[] methods, bool isMemberCall = false, Type instanceTargetType = null)
		{
			this.instance = instance;
			this.instanceTargetType = instanceTargetType;
			this.methods = methods;
			this.isMemberCall = isMemberCall;

			if (methods == null || methods.Length == 0)
				throw new ArgumentOutOfRangeException(nameof(methods));
			Open = instance == null && !methods[0].IsStatic;
		} // ctor

		/// <summary></summary>
		/// <param name="parameter"></param>
		/// <returns></returns>
		DynamicMetaObject IDynamicMetaObjectProvider.GetMetaObject(Expression parameter)
			=> new LuaOverloadedMethodMetaObject(parameter, this);

		#endregion

		#region -- GetDelegate, GetMethod ---------------------------------------------

		// Bind once per visible method set and tuple of actual CLR types. Never
		// capture the receiver in a rule shared by different host objects.
		internal static DynamicMetaObject BindGenericArguments(DynamicMetaObject target, GetIndexBinder binder, DynamicMetaObject[] indexes)
		{
			if (indexes.Any(i => !i.HasValue))
				return binder.Defer(target, indexes);

			var method = (ILuaMethod)target.Value;
			var receiver = Expression.Property(Expression.Convert(target.Expression, typeof(ILuaMethod)), Lua.MethodInstancePropertyInfo);
			var restrictions = LuaMethod.BindInvokeRestrictions(target.Expression, method)
				.Merge(Lua.GetMethodSignatureRestriction(target, indexes));
			Expression[] projected = null;
			for (var i = 0; i < indexes.Length; i++)
			{
				var index = indexes[i];
				if (index.Value is System.Type or LuaType)
					restrictions = restrictions.Merge(BindingRestrictions.GetInstanceRestriction(index.Expression, index.Value));
				else if (index.Value is IReflectableType)
				{
					// A token can change its type without changing identity. Read it once per
					// call and let the existing CLR Type rule cache the closed method.
					projected ??= indexes.Select(arg => arg.Expression).Prepend(target.Expression).ToArray();
					projected[i + 1] = ReflectedType(index, i + 1);
				}
				// The same unresolved wrapper can acquire a type after an assembly loads.
				if (index.Value is LuaType { Type: null } late)
					restrictions = restrictions.Merge(BindingRestrictions.GetExpressionRestriction(Expression.ReferenceEqual(
						Expression.Property(Expression.Constant(late), Lua.TypeTypePropertyInfo), Expression.Constant(null, typeof(Type)))));
			}

			if (projected != null)
				return new DynamicMetaObject(Expression.Dynamic(binder, binder.ReturnType, projected), restrictions);

			Expression result;
			try
			{
				var typeArguments = indexes.Select((index, i) => SignatureType(index.Value, i + 1)).ToArray();
				var closed = CloseGenericMethods(method, typeArguments, (binder as ILuaBinder)?.Module);
				if (method is LuaOverloadedMethod { propertySelection: true }
					&& LuaEmit.PropertyMethod(closed, method.Instance == null ? null : method.Type) is MethodInfo property)
				{
					var call = LuaMethod.BindCall(target, binder, Array.Empty<DynamicMetaObject>(), property);
					var value = binder is Lua.LuaGetIndexBinder { SingleResult: true }
						? LuaEmit.SinglePropertyResult(call.Expression, property.ReturnType) : call.Expression;
					return new DynamicMetaObject(value, restrictions);
				}
				result = SelectedMethod(method, receiver, closed);
			}
			catch (LuaRuntimeException ex)
			{
				result = Lua.ThrowExpression(ex.Message);
			}
			return new DynamicMetaObject(result, restrictions);
		}

		private static Expression SelectedMethod(ILuaMethod method, Expression receiver, MethodInfo[] candidates)
		{
			var first = candidates[0];
			var group = candidates.Length == 1 ? null : candidates;
			// A temporary group retained self only in case it selected a property.
			if (LuaMethod.IsOpen(method) || method is LuaOverloadedMethod { propertySelection: true, Instance: not null })
				return LuaMethod.OpenExpression(method.Type, first, group);

			var member = Expression.Constant(method.IsMemberCall);
			var owner = Expression.Constant(method.IsExtension || first.IsStatic && method.Instance != null ? method.Type : null, typeof(Type));
			return group == null
				? Expression.New(Lua.MethodConstructorInfo, receiver, Expression.Constant(first, typeof(MethodInfo)), member, owner)
				: Expression.New(Lua.OverloadedMethodConstructorInfo, receiver, Expression.Constant(group), member, owner);
		}

		private static Expression ReflectedType(DynamicMetaObject index, int position)
			=> Expression.Call(typeof(LuaOverloadedMethod), nameof(SignatureType), null,
				Lua.EnsureType(index.Expression, typeof(object)), Expression.Constant(position));

		internal static Type SignatureType(object value, int position)
			=> value switch
			{
				Type type => type,
				LuaType luaType => luaType.Type ?? throw new LuaRuntimeException($"Unknown CLR type '{luaType.FullName}' at parameter {position}.", null),
				IReflectableType token when token.GetTypeInfo()?.AsType() is Type resolved => resolved,
				_ => throw new LuaRuntimeException($"Expected CLR type at parameter {position}.", null)
			};

		internal static Expression SelectOverload(Expression target, Type[] signature, Expression module)
			=> Expression.Dynamic(new SignatureBinder(signature), typeof(object), Lua.EnsureType(target, typeof(object)),
				module ?? Expression.Constant(null, typeof(Assembly)));

		// Cache resolution at the selector site. Different method groups, module
		// grants and receiver types require different rules, but instances do not.
		private sealed class SignatureBinder : DynamicMetaObjectBinder
		{
			private readonly Type[] signature;

			internal SignatureBinder(Type[] signature)
				=> this.signature = signature;

			public override DynamicMetaObject Bind(DynamicMetaObject target, DynamicMetaObject[] args)
			{
				if (target.Value is not (LuaMethod or LuaOverloadedMethod))
					return new DynamicMetaObject(Lua.ThrowExpression("A function signature requires a CLR method."), Lua.GetSimpleRestriction(target));

				var method = (ILuaMethod)target.Value;
				var receiver = Expression.Property(Expression.Convert(target.Expression, typeof(ILuaMethod)), Lua.MethodInstancePropertyInfo);
				var module = (Assembly)args[0].Value;
				var restrictions = LuaMethod.BindInvokeRestrictions(target.Expression, method)
					.Merge(BindingRestrictions.GetInstanceRestriction(args[0].Expression, module));
				Expression result;
				try
				{
					foreach (var type in signature)
						if (!LuaMemberAccess.CanAccess(type, module))
							throw new LuaRuntimeException($"Parameter type '{type}' is inaccessible.", null);
					result = SelectedMethod(method, receiver, SelectExactSignature(method, signature));
				}
				catch (Exception ex) when (ex is LuaRuntimeException or LuaEmitException)
				{
					result = Lua.ThrowExpression(ex.Message);
				}
				return new DynamicMetaObject(result, restrictions);
			}
		}

		private static MethodInfo[] SelectExactSignature(ILuaMethod target, Type[] signature)
		{
			var candidates = target is LuaMethod one ? new[] { one.Method } : ((LuaOverloadedMethod)target).methods;
			var receiver = target.Instance?.GetType() ?? (LuaMethod.IsOpen(target) ? target.Type : null);
			var matches = new List<ClrOverload>();
			foreach (var candidate in candidates)
			{
				var extension = candidate.IsStatic && receiver != null;
				var offset = extension ? 1 : 0;
				if (candidate.GetParameters().Length != signature.Length + offset)
					continue;
				var method = candidate;
				if (method.ContainsGenericParameters)
				{
					var types = signature.Select(t => t.IsByRef ? t.GetElementType() : t).ToArray();
					method = LuaEmit.CloseMethod(method, new CallInfo(types.Length), types, extension ? target.Type : null);
					if (method == null)
						continue;
				}
				var parameters = method.GetParameters();
				if (extension && !ClrOverload.CanConvert(target.Type, parameters[0].ParameterType))
					continue;
				var i = 0;
				for (; i < signature.Length; i++)
				{
					var parameter = parameters[i + offset];
					var type = parameter.ParameterType;
					if (type.IsByRef && !LuaEmit.RequiresReference(parameter))
						type = type.GetElementType();
					if (type != signature[i])
						break;
				}
				if (i != signature.Length)
					continue;
				if (matches.Any(m => Implementation(receiver, (MethodInfo)m.Member) == Implementation(receiver, method)))
					continue;
				matches.Add(ClrOverload.Exact(method, signature, extension));
			}
			if (matches.Count == 0)
				throw new LuaRuntimeException($"No exact overload for {target.Type}.{target.Name}({String.Join(", ", signature.Select(t => t.ToString()))}).", null);
			try
			{
				return new[] { (MethodInfo)ClrOverload.Select(matches, signature, receiver == null ? null : target.Type) };
			}
			catch (LuaEmitException e) when (e.Code == LuaEmitException.AmbiguousCall && receiver?.IsInterface == true
				&& matches.All(m => m.Member.DeclaringType.IsInterface))
			{
				// Only self can tell whether two inherited interface declarations
				// share one implementation. Keep just the exact matches until then.
				return matches.Select(m => (MethodInfo)m.Member).ToArray();
			}
		}

		// Brackets supply generic type arguments only. Multiple candidates can
		// survive substitution and are ranked when the resulting group is called.
		private static MethodInfo[] CloseGenericMethods(ILuaMethod target, Type[] typeArguments, LuaMemberAccess module)
		{
			string Description() => $"{target.Type}.{target.Name}({String.Join(", ", typeArguments.Select(t => t.ToString()))})";

			foreach (var argument in typeArguments)
			{
				if (argument.IsByRefLike)
					throw new LuaRuntimeException("Cannot use a scoped view as a generic argument.", null);
				if (!LuaMemberAccess.CanAccess(argument, module))
					throw new LuaRuntimeException($"Generic argument '{argument}' is inaccessible.", null);
			}
			var candidates = target is LuaMethod one ? new[] { one.Method } : ((LuaOverloadedMethod)target).methods;
			List<MethodInfo> closed = null;
			foreach (var candidate in candidates)
			{
				if (!candidate.IsGenericMethodDefinition || candidate.GetGenericArguments().Length != typeArguments.Length)
					continue;
				closed ??= new List<MethodInfo>();
				MethodInfo method;
				try { method = candidate.MakeGenericMethod(typeArguments); }
				catch (ArgumentException) { continue; }
				if (method.ContainsGenericParameters)
					continue;
				if (method.IsStatic && (target.Instance != null || LuaMethod.IsOpen(target)))
				{
					var receiver = LuaType.ExtensionReceiver(method.GetParameters()[0]);
					if (!ClrOverload.IsStringSpanConversion(target.Type, receiver) &&
						(!receiver.IsAssignableFrom(target.Type) || target.Type.IsArray && !ClrOverload.CanConvert(target.Type, receiver)))
						continue;
				}
				closed.Add(method);
			}

			if (closed == null)
				throw new LuaRuntimeException($"No generic method accepts the supplied type arguments for {Description()}.", null);
			if (closed.Count == 0)
				throw new LuaRuntimeException($"No applicable generic method for {Description()}.", null);
			return closed.ToArray();
		}

		internal MethodInfo[] CallCandidates(Type receiver)
			=> Open && Type.IsInterface && methods.Length > 1
				? DistinctImplementations(methods, receiver).ToArray()
				: methods;

		internal static IEnumerable<T> DistinctImplementations<T>(IEnumerable<T> members, Type receiver) where T : MemberInfo
			=> members.DistinctBy(m => m is MethodInfo method ? (MemberInfo)Implementation(receiver, method) : m);

		// Enumeration includes base declarations, overrides and implemented interfaces.
		// Only different implementations of the same signature constitute ambiguity.
		private static MethodInfo Implementation(Type type, MethodInfo method)
		{
			if (type != null && !type.IsInterface && method.DeclaringType.IsInterface)
			{
				// The CLR does not expose a generic interface map for vector arrays.
				if (type.IsSZArray && method.DeclaringType.IsGenericType)
					return method;
				var map = type.GetInterfaceMap(method.DeclaringType);
				// Interface maps contain definitions even when selection already
				// substituted the type arguments. Compare the same closed methods.
				var definition = method.IsConstructedGenericMethod ? method.GetGenericMethodDefinition() : method;
				var i = Array.IndexOf(map.InterfaceMethods, definition);
				if (i >= 0)
					method = method.IsConstructedGenericMethod
						? map.TargetMethods[i].MakeGenericMethod(method.GetGenericArguments())
						: map.TargetMethods[i];
			}
			return method.GetBaseDefinition();
		}

		private MethodInfo FindMethod(bool exactMatchesOnly, CallInfo callInfo, params Type[] types)
		{
			if (exactMatchesOnly)
			{
				if (callInfo.ArgumentNames.Count > 0)
					throw new ArgumentException("Named parameters not allowed,");

				for (var i = 0; i < methods.Length; i++)
				{
					var parameterInfo = methods[i].GetParameters();
					if (parameterInfo.Length == types.Length)
					{
						var match = true;
						for (var j = 0; j < parameterInfo.Length; j++)
							if (!parameterInfo[j].ParameterType.GetTypeInfo().IsAssignableFrom(types[j].GetTypeInfo()))
							{
								match = false;
								break;
							}
						if (match)
							return methods[i];
					}
				}

				return null;
			}
			else
				return LuaEmit.FindMember<MethodInfo, Type>(methods, callInfo, types, t => t, true);
		} // func FindMethod

		/// <summary>Finds the delegate from the signature.</summary>
		/// <param name="exactMatchesOnly"><c>true </c>type must match exact. <c>false</c>, the types only should assignable.</param>
		/// <param name="types">Types</param>
		/// <returns></returns>
		public Delegate GetDelegate(bool exactMatchesOnly, params Type[] types)
		{
			var mi = FindMethod(exactMatchesOnly, new CallInfo(types.Length), types);
			return mi == null ? null : Parser.CreateDelegate(instance, mi);
		} // func GetDelegate

		/// <summary>Finds the delegate from the signature.</summary>
		/// <param name="callInfo"></param>
		/// <param name="types"></param>
		/// <returns></returns>
		public Delegate GetDelegate(CallInfo callInfo, params Type[] types)
		{
			var mi = FindMethod(false, callInfo, types);
			return mi == null ? null : Parser.CreateDelegate(instance, mi);
		} // func GetDelegate


		/// <summary>Gets the delegate from the index</summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public Delegate GetDelegate(int index)
		{
			return index >= 0 && index < methods.Length ? Parser.CreateDelegate(instance, methods[index]) : null;
		} // func GetDelegate

		private LuaMethod WrapMethod(MethodInfo method)
			=> method == null ? null : Open ? LuaMethod.OpenSingle(Type, method) : new LuaMethod(instance, method);

		/// <summary>Finds the method from the signature</summary>
		/// <param name="exactMatchesOnly"><c>true </c>type must match exact. <c>false</c>, the types only should assignable.</param>
		/// <param name="types"></param>
		/// <returns></returns>
		public LuaMethod GetMethod(bool exactMatchesOnly, params Type[] types)
			=> WrapMethod(FindMethod(exactMatchesOnly, new CallInfo(types.Length), types));

		/// <summary>Finds the method from the signature.</summary>
		/// <param name="callInfo"></param>
		/// <param name="types"></param>
		/// <returns></returns>
		public LuaMethod GetMethod(CallInfo callInfo, params Type[] types)
			=> WrapMethod(FindMethod(false, callInfo, types));

		/// <summary>Gets the method from the index</summary>
		/// <param name="index">Index</param>
		/// <returns></returns>
		public LuaMethod GetMethod(int index)
			=> index >= 0 && index < methods.Length ? WrapMethod(methods[index]) : null;

		#endregion

		/// <summary></summary>
		/// <returns></returns>
		public IEnumerator<Delegate> GetEnumerator()
			=> (from c in methods select Parser.CreateDelegate(instance, c)).GetEnumerator();

		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
			=> GetEnumerator();

		/// <summary></summary>
		/// <returns></returns>
		public override string ToString()
			=> methods[0].DeclaringType.Name + "." + methods[0].Name + " overloaded";

		/// <summary></summary>
		/// <param name="index"></param>
		/// <returns></returns>
		public LuaMethod this[int index] => GetMethod(index);
		/// <summary></summary>
		/// <param name="types"></param>
		/// <returns></returns>
		public LuaMethod this[params Type[] types] => GetMethod(true, types);

		/// <summary>Name of the member.</summary>
		public string Name => methods[0].Name;
		/// <summary>Type that is the owner of the member list</summary>
		public Type Type => instanceTargetType ?? methods[0].DeclaringType;
		/// <summary>Instance, that belongs to the member.</summary>
		public object Instance => instance;
		/// <summary>Self parameter</summary>
		public bool IsMemberCall => isMemberCall;
		/// <summary>Count of overloade members.</summary>
		public int Count => methods.Length;
		/// <summary>Is this an extension method.</summary>
		public bool IsExtension => instanceTargetType is not null;
	} // class LuaOverloadedMethod

	#endregion

	#region -- class LuaEvent ---------------------------------------------------------

	/// <summary></summary>
	public sealed class LuaEvent : ILuaMethod, IDynamicMetaObjectProvider
	{
		#region -- class LuaEventMetaObject -------------------------------------------

		private class LuaEventMetaObject : DynamicMetaObject
		{
			private const string csAdd = "add";
			private const string csDel = "del";
			private const string csRemove = "remove";

			public LuaEventMetaObject(Expression parameter, LuaEvent value)
				: base(parameter, BindingRestrictions.Empty, value)
			{
			} // ctor

			#region -- BindAddMethod, BindRemoveMethod, BindGetMember -----------------

			private DynamicMetaObject BindAddMethod(DynamicMetaObjectBinder binder, DynamicMetaObject[] args)
			{
				var value = (LuaEvent)Value;
				return LuaMethod.BindCall(this, binder, args, value.eventInfo.AddMethod);
			} // func BindAddMethod

			private DynamicMetaObject BindRemoveMethod(DynamicMetaObjectBinder binder, DynamicMetaObject[] args)
			{
				var value = (LuaEvent)Value;
				return LuaMethod.BindCall(this, binder, args, value.eventInfo.RemoveMethod);
			} // func BindRemoveMethod

			private DynamicMetaObject BindGetMember(DynamicMetaObjectBinder binder, PropertyInfo piMethodGet)
			{
				var value = (LuaEvent)Value;
				return new DynamicMetaObject(
					Lua.EnsureType(
						Expression.New(Lua.MethodConstructorInfo,
							Expression.Property(Lua.EnsureType(Expression, typeof(ILuaMethod)), Lua.MethodInstancePropertyInfo),
							Expression.Property(Lua.EnsureType(Expression, typeof(LuaEvent)), piMethodGet),
							Expression.Constant(false),
							Expression.Constant(null, typeof(Type))
						),
						binder.ReturnType
					),
					LuaMethod.BindInvokeRestrictions(Expression, value)
				);
			} // func BindGetMember

			#endregion

			#region -- Binder ---------------------------------------------------------

			public override DynamicMetaObject BindBinaryOperation(BinaryOperationBinder binder, DynamicMetaObject arg)
			{
				if (binder.Operation == ExpressionType.LeftShift)  // << translate to add, not useable under lua
					return BindAddMethod(binder, new DynamicMetaObject[] { arg });
				else if (binder.Operation == ExpressionType.RightShift) // >> translate to remove, not useable under lua
					return BindRemoveMethod(binder, new DynamicMetaObject[] { arg });
				else
					return base.BindBinaryOperation(binder, arg);
			} // func BindBinaryOperation

			public override DynamicMetaObject BindGetMember(GetMemberBinder binder)
			{
				var stringComparison = binder.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
				if (String.Compare(binder.Name, csAdd, stringComparison) == 0)
				{
					return BindGetMember(binder, Lua.AddMethodInfoPropertyInfo);
				}
				else if (String.Compare(binder.Name, csDel, stringComparison) == 0 ||
					String.Compare(binder.Name, csRemove, stringComparison) == 0)
				{
					return BindGetMember(binder, Lua.RemoveMethodInfoPropertyInfo);
				}
				else
					return base.BindGetMember(binder);
			} // func BindGetMember

			public override DynamicMetaObject BindInvokeMember(InvokeMemberBinder binder, DynamicMetaObject[] args)
			{
				var stringComparison = binder.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
				if (String.Compare(binder.Name, csAdd, stringComparison) == 0)
				{
					return BindAddMethod(binder, args);
				}
				else if (String.Compare(binder.Name, csDel, stringComparison) == 0 ||
					String.Compare(binder.Name, csRemove, stringComparison) == 0)
				{
					return BindRemoveMethod(binder, args);
				}
				else
					return base.BindInvokeMember(binder, args);
			} // func BindInvokeMember

			#endregion
		} // class LuaEventMetaObject

		#endregion

		private readonly object instance;
		private readonly EventInfo eventInfo;

		#region -- Ctor/Dtor ----------------------------------------------------------

		internal LuaEvent(object instance, EventInfo eventInfo)
		{
			this.instance = instance;
			this.eventInfo = eventInfo ?? throw new ArgumentNullException(nameof(eventInfo));
		} // ctor

		DynamicMetaObject IDynamicMetaObjectProvider.GetMetaObject(Expression parameter)
			=> new LuaEventMetaObject(parameter, this);

		#endregion

		/// <summary></summary>
		/// <returns></returns>
		public override string ToString()
			=> "event: " + eventInfo.Name;

		/// <summary>Name of the event.</summary>
		public string Name => eventInfo.Name;
		/// <summary>Type that is the owner of the member list</summary>
		public Type Type => eventInfo.DeclaringType;
		/// <summary>Instance, that belongs to the member.</summary>
		public object Instance => instance;

		bool ILuaMethod.IsExtension => false;
		bool ILuaMethod.IsMemberCall => false;

		internal MethodInfo AddMethodInfo => eventInfo.AddMethod;
		internal MethodInfo RemoveMethodInfo => eventInfo.RemoveMethod;
		internal MethodInfo RaiseMethodInfo => eventInfo.RaiseMethod;
	} // class LuaEvent

	#endregion
}