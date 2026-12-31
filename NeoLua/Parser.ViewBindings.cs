using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		internal enum BoxTarget { Object, TableValue, TableOperand }

		internal static Expression ExportValue(Expression value, bool writable, BoxTarget destination = BoxTarget.Object)
		{
			var type = value.Type;
			var contracts = type.GetInterfaces();
			if (!contracts.Contains(typeof(IBoxable)))
				return Expression.Block(value, Lua.ThrowExpression(destination != BoxTarget.Object
					? $"Cannot store ref struct '{type.Name}' in a table. Consider implementing 'IBoxable' on '{type.Name}'."
					: $"Cannot convert ref struct '{type.Name}' to 'object'. Consider implementing 'IBoxable' on '{type.Name}'."));

			// A ref struct cannot be cast to the interface. Use the actual
			// implementation, including a private explicit implementation.
			var mutable = writable && contracts.Contains(typeof(IBoxableMutable));
			var map = type.GetInterfaceMap(mutable ? typeof(IBoxableMutable) : typeof(IBoxable));
			var method = map.TargetMethods.Single();
			Expression Invoke(Expression target)
			{
				var hook = Expression.Call(target, method);
				return type.IsByRefLike ? GuardViewScope(hook) : hook;
			}

			// A producer may yield until it returns the view. Evaluate it once
			// before guarding the hook. Keep a writable caller's actual address.
			Expression call;
			if (!writable && (type.IsByRefLike && value is not ParameterExpression || !LuaEmit.IsReadOnly(type, method)))
			{
				var copy = Expression.Variable(type);
				call = Expression.Block(new[] { copy }, Expression.Assign(copy, value), Invoke(copy));
			}
			else
				call = Invoke(value);
			var box = Expression.Call(typeof(LuaStruct), nameof(LuaStruct.RequireBox), null, call, Expression.Constant(mutable));
			return destination == BoxTarget.TableOperand ? Expression.Call(typeof(LuaStruct), nameof(LuaStruct.SingleBox), null, box) : box;
		}

		// Native views need no erased address. A Lua binding either holds a
		// readonly value or names one of the delegate's actual ref parameters.
		// Copy the selection on assignment, independently of later rebinding.
		private sealed class ViewBindings : DynamicExpressionVisitor
		{
			private readonly HashSet<Expression> iterators;
			private readonly Dictionary<ParameterExpression, ParameterExpression> origins = new();
			private readonly Dictionary<ParameterExpression, ParameterExpression> values = new();
			private readonly List<(Expression Parameter, bool Writable)> references = new();

			internal ViewBindings(HashSet<Expression> iterators) => this.iterators = iterators;

			private sealed class Fields : DynamicExpressionVisitor
			{
				internal readonly HashSet<FieldInfo> Used = new();
				protected override Expression VisitMember(MemberExpression node)
				{
					if (node.Type.IsByRefLike && node.Member is FieldInfo field)
						Used.Add(field);
					return base.VisitMember(node);
				}
			}

			protected override Expression VisitLambda<T>(Expression<T> node)
			{
				if (references.Count != 0)
					return new ViewBindings(iterators).Visit(node);

				var variables = new List<ParameterExpression>();
				var body = new List<Expression>();
				var signature = node.Type.GetMethod("Invoke").GetParameters();
				for (int i = 0; i < node.Parameters.Count; i++)
				{
					var parameter = node.Parameters[i];
					if (!parameter.IsByRef || !parameter.Type.IsByRefLike)
						continue;
					var info = signature[i];
					references.Add((parameter, !info.IsIn && info.GetRequiredCustomModifiers().Length == 0));
					var origin = Expression.Variable(typeof(int));
					var value = Expression.Variable(parameter.Type);
					origins.Add(parameter, origin);
					values.Add(parameter, value);
					variables.Add(origin);
					variables.Add(value);
					body.Add(Expression.Assign(origin, Expression.Constant(references.Count)));
				}
				if (references.Count == 0)
					return node.Update(Visit(node.Body), node.Parameters);
				// Retain the complete field path, never a copy of the value at
				// the time of the read. Only paths used by this body are needed.
				var fields = new Fields();
				fields.Visit(node.Body);
				for (int i = 0; i < references.Count; i++)
				{
					var (target, writable) = references[i];
					foreach (var field in fields.Used.Where(f => f.DeclaringType == target.Type))
						references.Add((Expression.Field(target, field), writable && !field.IsInitOnly));
				}
				foreach (var parameter in node.Parameters)
					if (!parameter.IsByRef && references.Any(r => r.Parameter.Type == parameter.Type))
					{
						var origin = Expression.Variable(typeof(int));
						variables.Add(origin);
						origins.Add(parameter, origin);
					}
				body.Add(Visit(node.Body));
				return node.Update(Expression.Block(variables, body), node.Parameters);
			}

			protected override Expression VisitBlock(BlockExpression node)
			{
				if (references.Count == 0)
					return base.VisitBlock(node);
				// Compiler-owned iterator and out storage must remain addressable even
				// if a ref parameter has the same type as a deconstructed component.
				var locals = node.Variables.Where(p => !iterators.Contains(p) && references.Any(r => r.Parameter.Type == p.Type)).ToArray();
				foreach (var p in locals)
					origins[p] = Expression.Variable(typeof(int));
				return node.Update(node.Variables.Concat(locals.Select(p => origins[p])), Visit(node.Expressions));
			}

			private ParameterExpression Value(ParameterExpression p)
				=> values.TryGetValue(p, out var value) ? value : p;

			private Expression Select(Expression receiver, Func<Expression, bool, Expression> access)
			{
				if (receiver is MemberExpression { Member: FieldInfo field } member && member.Expression?.Type.IsByRefLike == true)
					return Select(member.Expression, (target, writable) => access(member.Update(target), writable && !field.IsInitOnly));
				if (receiver is not ParameterExpression p || !origins.TryGetValue(p, out var origin))
					return access(Visit(receiver), false);
				var result = access(Value(p), false);
				for (int i = 0; i < references.Count; i++)
				{
					var (parameter, writable) = references[i];
					if (parameter.Type == p.Type)
						result = Expression.Condition(Expression.Equal(origin, Expression.Constant(i + 1)),
							access(parameter, writable), result);
				}
				return result;
			}

			protected override Expression VisitExtension(Expression node)
				=> node is ViewRegion region && region.Requested == typeof(object)
					? Select(region.Body, (value, writable) => ExportValue(value, writable, region.Destination)) : base.VisitExtension(node);

			protected override Expression VisitParameter(ParameterExpression node)
				=> origins.ContainsKey(node) ? Select(node, (value, _) => value) : node;

			private static Expression Deny(Expression target, IEnumerable<Expression> inputs, Type result)
				=> Expression.Block(inputs.Prepend(target).Append(
					Lua.ThrowExpression($"Cannot edit an immutable scoped view '{target.Type.Name}'.", result)));

			private Expression Origin(Expression source)
			{
				if (source is ParameterExpression p && origins.TryGetValue(p, out var origin))
					return origin;
				if (source is MemberExpression { Member: FieldInfo field } member && member.Expression != null
					&& Origin(member.Expression) is Expression parent)
				{
					Expression index = Expression.Constant(0);
					for (int i = 0; i < references.Count; i++)
						if (references[i].Parameter is MemberExpression child && child.Member == field)
						{
							var owner = references.FindIndex(r => r.Parameter == child.Expression);
							index = Expression.Condition(Expression.Equal(parent, Expression.Constant(owner + 1)),
								Expression.Constant(i + 1), index);
						}
					return index;
				}
				return null;
			}

			// A ref receiver may be an alias declared in a shorter scope.
			// Its mutable members can retain any unscoped view argument.
			private Expression CheckRetention(Expression target, MethodInfo method, IEnumerable<Expression> inputs, Expression operation)
			{
				if (LuaEmit.IsReadOnly(target.Type, method))
					return operation;
				var parameters = method?.GetParameters();
				int i = 0;
				foreach (var input in inputs)
				{
					var parameter = parameters?[i++];
					if (!input.Type.IsByRefLike || parameter?.IsDefined(typeof(ScopedRefAttribute), false) == true)
						continue;
					var error = Expression.Block(inputs.Select(Visit).Append(
						Lua.ThrowExpression("Cannot retain a scoped view in caller storage.", operation.Type)));
					var origin = Origin(input);
					if (origin == null)
						return error;
					operation = Expression.Condition(Expression.Equal(origin, Expression.Constant(0)), error, operation);
				}
				return operation;
			}

			protected override Expression VisitBinary(BinaryExpression node)
			{
				if (node.NodeType != ExpressionType.Assign)
					return base.VisitBinary(node);
				if (node.Left is ParameterExpression p && origins.TryGetValue(p, out var origin))
				{
					var value = Value(p);
					if (Origin(node.Right) is Expression source)
						return Expression.Block(
							Expression.IfThen(Expression.Equal(source, Expression.Constant(0)), Expression.Assign(value, Visit(node.Right))),
							Expression.Assign(origin, source), Visit(p));
					return Expression.Block(Expression.Assign(value, Visit(node.Right)),
						Expression.Assign(origin, Expression.Constant(0)), value);
				}
				if (node.Left is MemberExpression member && member.Expression?.Type.IsByRefLike == true)
				{
					var right = Visit(node.Right);
					var setter = (member.Member as PropertyInfo)?.SetMethod;
					return Select(member.Expression, (target, writable) =>
						writable || LuaEmit.IsReadOnly(target.Type, setter)
							? CheckRetention(target, setter, new[] { node.Right }, Expression.Assign(member.Update(target), right))
							: Deny(target, new[] { right }, node.Type));
				}
				if (node.Left is IndexExpression index && index.Object.Type.IsByRefLike)
				{
					var right = Visit(node.Right);
					var args = Visit(index.Arguments);
					return Select(index.Object, (target, writable) =>
						writable || LuaEmit.IsReadOnly(target.Type, index.Indexer.SetMethod)
							? CheckRetention(target, index.Indexer.SetMethod, index.Arguments.Append(node.Right), Expression.Assign(index.Update(target, args), right))
							: Deny(target, args.Append(right), node.Type));
				}
				return base.VisitBinary(node);
			}

			protected override Expression VisitMethodCall(MethodCallExpression node)
			{
				if (node.Object?.Type.IsByRefLike != true || iterators.Contains(node.Object))
					return base.VisitMethodCall(node);
				var args = Visit(node.Arguments);
				return Select(node.Object, (target, writable) =>
					writable || LuaEmit.IsReadOnly(target.Type, node.Method)
						? CheckRetention(target, node.Method, node.Arguments, node.Update(target, args)) : Deny(target, args, node.Type));
			}

			private Expression Getter(Expression receiver, MethodInfo getter, Func<Expression, Expression> read, IEnumerable<Expression> inputs = null)
				=> Select(receiver, (target, writable) =>
				{
					if (writable || LuaEmit.IsReadOnly(target.Type, getter))
						return inputs == null ? read(target) : CheckRetention(target, getter, inputs, read(target));
					var copy = Expression.Variable(target.Type);
					return Expression.Block(new[] { copy }, Expression.Assign(copy, target), read(copy));
				});

			protected override Expression VisitMember(MemberExpression node)
				=> node.Expression?.Type.IsByRefLike == true && node.Member is PropertyInfo property && !iterators.Contains(node.Expression)
					? Getter(node.Expression, property.GetMethod, node.Update) : base.VisitMember(node);

			protected override Expression VisitIndex(IndexExpression node)
				=> node.Object.Type.IsByRefLike
					? Getter(node.Object, node.Indexer.GetMethod, target => node.Update(target, Visit(node.Arguments)), node.Arguments)
					: base.VisitIndex(node);
		}
	}
}
