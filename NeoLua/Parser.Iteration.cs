using System;
using System.Collections;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		private sealed class TypedIteration
		{
			private readonly Expression input;
			private readonly ParameterExpression source, cursor;
			private readonly Expression start, moveNext, dispose;
			private readonly bool needsTypeCheck;
			public Expression Current { get; }

			private TypedIteration(Expression input)
			{
				this.input = input;
				source = Expression.Variable(input.Type, "#source");
				cursor = Expression.Variable(typeof(int), "#index");
				start = Expression.Constant(-1);
				moveNext = Expression.LessThan(Expression.PreIncrementAssign(cursor), Expression.ArrayLength(source));
				Current = Expression.ArrayIndex(source, cursor);
				// The CLR allows some signed, unsigned and enum arrays to share a
				// declared type. Reading through that alias can change the value.
				needsTypeCheck = Current.Type.IsPrimitive || Current.Type.IsEnum;
			}

			private TypedIteration(Expression input, bool isList, MethodInfo open, MethodInfo move, PropertyInfo current, MethodInfo close)
			{
				this.input = input;
				needsTypeCheck = isList;
				source = Expression.Variable(input.Type, "#source");
				cursor = Expression.Variable(open.ReturnType, "#enumerator");
				start = open.IsStatic ? Expression.Call(open, source) : Expression.Call(source, open);
				moveNext = Expression.Call(cursor, move);
				Current = Expression.Property(cursor, current);
				if (close != null)
					dispose = Expression.Call(cursor, close);
				else if (!cursor.Type.IsSealed)
					dispose = Expression.Call(typeof(Parser), nameof(DisposeEnumerator), null, cursor);
			}

			private static MethodInfo PatternMethod(Type type, string name)
			{
				var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
					.Where(m => m.Name == name && !m.IsGenericMethod && m.GetParameters().Length == 0).ToArray();
				return methods.Length == 1 ? methods[0] : null;
			}

			// Generated queries can declare the extension beside a component type.
			private static MethodInfo ExtensionEnumerator(Type type)
				=> type.GetGenericArguments().Append(type).Select(c => c.Assembly).Distinct()
					.Where(a => !a.IsDynamic)
					.SelectMany(c => c.GetExportedTypes())
					.Where(c => c.IsAbstract && c.IsSealed && c.IsDefined(typeof(ExtensionAttribute), false))
					.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Static))
					.FirstOrDefault(c => c.Name == "GetEnumerator" && !c.ContainsGenericParameters
						&& c.IsDefined(typeof(ExtensionAttribute), false)
						&& c.GetParameters() is var p && p.Length == 1 && p[0].ParameterType == type);

			private static bool Supported(Type type)
				=> type != null && type.IsVisible && !type.IsByRef && !type.IsPointer && !type.IsFunctionPointer && type != typeof(void);

			public static TypedIteration TryCreate(Scope scope, Expression input)
			{
				var type = input.Type;
				if (!Supported(type) || scope.Options.GetType() != typeof(LuaCompileOptions) || scope.Options.DynamicSandbox != null)
					return null;
				if (type.IsSZArray && Supported(type.GetElementType()))
					return new TypedIteration(input);

				// Established Lua and IEnumerable protocols retain priority. An unsealed
				// source can gain either protocol in a derived runtime type.
				var list = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);
				if (!list && (!type.IsSealed || typeof(IEnumerable).IsAssignableFrom(type)
					|| typeof(IDynamicMetaObjectProvider).IsAssignableFrom(type) || typeof(ILuaValues).IsAssignableFrom(type)
					|| typeof(ILuaMethod).IsAssignableFrom(type)))
					return null;

				var open = PatternMethod(type, "GetEnumerator") ?? ExtensionEnumerator(type);
				var cursor = open?.ReturnType;
				if (!Supported(cursor))
					return null;
				var move = PatternMethod(cursor, "MoveNext");
				var properties = cursor.GetProperties(BindingFlags.Instance | BindingFlags.Public)
					.Where(p => p.Name == "Current" && p.GetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0).ToArray();
				if (move?.ReturnType != typeof(bool) || properties.Length != 1 || !Supported(properties[0].PropertyType))
					return null;

				var close = PatternMethod(cursor, "Dispose");
				if (close?.ReturnType != typeof(void))
					close = typeof(IDisposable).IsAssignableFrom(cursor) ? typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose)) : null;
				return new TypedIteration(input, list, open, move, properties[0], close);
			}

			private Expression Initialize(LoopScope scope, Token token, ParameterExpression local)
			{
				// Keep object aliases intact. Only a fresh value from a typed element
				// read can become an immutable snapshot. Preserve annotation conversions.
				if (scope.Root.ObjectLocals.Contains(local))
					return AssignLocal(scope, token, local, Current);
				if (local.Type == typeof(object) && scope.GetStructType(local) == null)
					return Expression.Assign(local, Lua.EnsureType(Current, typeof(object)));
				return AssignLocal(scope, token, local, local.Type == Current.Type || Current.Type.IsByRefLike
					? Current : Lua.EnsureType(Current, typeof(object)));
			}

			public Expression Generate(Scope iteratorScope, LoopScope scope, Token token, List<ParameterExpression> variables, bool infer)
			{
				var local = variables[0];
				if (needsTypeCheck && scope.GetStructType(local) != null)
					return null;
				Expression body, fallback = null;
				if (needsTypeCheck)
				{
					// A subclass can replace even the non-generic IEnumerator contract.
					// Keep a distinct binding on the exact-type branch so its initializer
					// can be inferred independently. Never duplicate a nested loop.
					var copy = new LoopBodyCopy(scope, local);
					var statements = copy.Visit(scope.SimpleLoopBody());
					if (statements == null || !copy.Simple)
						return null;
					local = copy.Local;
					body = Expression.Block(new[] { local }, Initialize(scope, token, local), statements);
					fallback = GenerateForLoop(iteratorScope, scope, token, variables, new Expression[] { source });
				}
				else
				{
					scope.InsertExpression(0, Initialize(scope, token, local));
					body = scope.ExpressionBlock;
					iteratorScope.FinishLabels();
				}

				if (infer && local.Type == typeof(object) && LocalInference.IsCandidate(Current))
					scope.RegisterCandidate(local);

				Expression loop = Expression.Block(Expression.Label(scope.ContinueLabel),
					Expression.IfThen(Expression.Not(moveNext), Expression.Goto(scope.BreakLabel)),
					body, Expression.Goto(scope.ContinueLabel), Expression.Label(scope.BreakLabel));
				if (dispose != null)
					loop = Expression.TryFinally(loop, dispose);
				if (cursor.Type.IsByRefLike)
				{
					scope.Root.Iterators.Add(cursor);
					loop = GuardViewScope(loop);
				}
				loop = Expression.Block(new[] { cursor }, Expression.Assign(cursor, start), CheckNotNull(cursor), loop);
				if (source.Type.IsByRefLike)
					loop = GuardViewScope(loop);
				if (fallback != null)
					loop = Expression.IfThenElse(Expression.TypeEqual(source, source.Type), loop, fallback);
				return Expression.Block(new[] { source }, Expression.Assign(source, input), CheckNotNull(source), loop);
			}

			private static Expression CheckNotNull(ParameterExpression value)
				=> value.Type.IsValueType ? Expression.Empty()
					: Expression.IfThen(Expression.ReferenceEqual(value, Expression.Constant(null, value.Type)),
						Lua.ThrowExpression(Properties.Resources.rsNilNotCallable));

			private sealed class LoopBodyCopy : DynamicExpressionVisitor
			{
				private readonly Scope scope;
				private readonly ParameterExpression original;
				public ParameterExpression Local { get; }
				public bool Simple { get; private set; } = true;

				public LoopBodyCopy(Scope scope, ParameterExpression original)
				{
					this.scope = scope;
					this.original = original;
					Local = Expression.Variable(original.Type, original.Name);
					if (scope.Root.ObjectLocals.Contains(original))
						scope.Root.ObjectLocals.Add(Local);
				}

				protected override Expression VisitBinary(BinaryExpression node)
				{
					var copy = (BinaryExpression)base.VisitBinary(node);
					// A later ref use can pin a captured destination. Preserve its
					// pre-conversion value in both versions of the loop body.
					if (copy != node && node.NodeType == ExpressionType.Assign && scope.ConversionInput(node) is Expression input)
						scope.RecordConversion(copy, Visit(input));
					return copy;
				}

				public override Expression Visit(Expression node)
				{
					if (node is LabelExpression or LambdaExpression or TryExpression)
						Simple = false;
					return node == original ? Local : Simple ? base.Visit(node) : node;
				}
			}
		}
	}
}
