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

			private MethodInfo deconstruct;

			// A scoped row cannot go through LuaDeconstruction.Unpack(object). Bind the
			// complete out signature before parsing the body so each view stays on the stack.
			public bool TryDeconstruct(int count)
			{
				if (!Current.Type.IsByRefLike || needsTypeCheck)
					return false;
				var methods = Current.Type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
					.Where(m => m.Name == "Deconstruct" && !m.IsGenericMethod && m.ReturnType == typeof(void)
						&& m.GetParameters().Length == count && m.GetParameters().All(p => p.IsOut
							&& p.ParameterType.IsByRef && Supported(p.ParameterType.GetElementType())
							&& p.ParameterType.GetElementType().IsByRefLike)).ToArray();
				if (methods.Length != 1)
					return false;
				deconstruct = methods[0];
				return true;
			}

			public Type ElementType(int index) => deconstruct?.GetParameters()[index].ParameterType.GetElementType() ?? Current.Type;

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
					scope.InsertExpression(0, deconstruct == null ? Initialize(scope, token, local)
						: Expression.Call(Current, deconstruct, variables));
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

			private static object Binder(Expression expression)
				=> expression is DynamicExpression call ? call.Binder is LuaModuleBinder module ? module.Binder : call.Binder : null;

			// A bracketed call has already been bound as invoke(index(member, ...)).
			// Keep the call itself, including any side effects. Hints never replace name lookup.
			public static Expression TryHost(Scope outer, LoopScope scope, Token token, List<ParameterExpression> variables, Expression input)
			{
				var bind = scope.Options.BindIteration;
				if (bind == null || scope.Options.GetType() != typeof(LuaCompileOptions) || scope.Options.DynamicSandbox != null
					|| input is not DynamicExpression call || Binder(call) is not InvokeBinder { CallInfo: { ArgumentCount: 0 } }
					|| call.Arguments[0] is not DynamicExpression index || Binder(index) is not GetIndexBinder keys
					|| Binder(index.Arguments[0]) is not GetMemberBinder member || keys.CallInfo.ArgumentCount != variables.Count
					|| scope.SimpleLoopBody(variables.Count) is not Expression body)
					return null;

				var names = new string[variables.Count];
				for (int i = 0; i < names.Length; i++)
				{
					var argument = index.Arguments[i + 1];
					names[i] = (Binder(argument) as GetMemberBinder)?.Name ?? (argument as ParameterExpression)?.Name;
					if (names[i] == null)
						return null;
				}

				var value = Expression.Variable(typeof(object), "#input");
				var binding = bind(member.Name, names, value);
				if (binding == null)
					return null;
				var typed = TryCreate(scope, binding.Rows);
				if (typed == null || !typed.Current.Type.IsByRefLike || variables.Count > 1 && !typed.TryDeconstruct(variables.Count))
					return null;

				var loop = new LoopScope(outer);
				var locals = variables.Select((v, i) => loop.RegisterVariable(typed.ElementType(i), v.Name)).ToList();
				var copy = new ViewBody(scope, loop, variables, locals, binding);
				var statements = copy.Visit(body);
				if (!copy.Supported || !copy.StableInputs)
					return null;
				loop.AddExpression(statements);
				var direct = typed.Generate(new Scope(outer), loop, token, locals, true);
				var fallback = GenerateForLoop(outer, scope, token, variables, new Expression[] { value });
				return Expression.Block(new[] { value }, Expression.Assign(value, input),
					Expression.IfThenElse(copy.Guard, direct, fallback));
			}

			// Only replace operations whose behavior is known before the query opens.
			// Unknown calls may change the collection. Run their original loop by snapshot.
			private sealed class ViewBody : DynamicExpressionVisitor
			{
				private readonly LoopScope original, loop;
				private readonly Dictionary<ParameterExpression, ParameterExpression> views;
				private readonly LuaIterationBinding binding;
				private readonly HashSet<ParameterExpression> numbers = new(), tables = new(), written = new(), nonNumeric = new();
				public bool StableInputs => !tables.Overlaps(written) && !numbers.Overlaps(nonNumeric);
				public bool Supported { get; private set; } = true;
				public Expression Guard { get; private set; }

				public ViewBody(LoopScope original, LoopScope loop, List<ParameterExpression> variables,
					List<ParameterExpression> locals, LuaIterationBinding binding)
				{
					this.original = original;
					this.loop = loop;
					this.binding = binding;
					Guard = binding.Matches;
					views = variables.Zip(locals).ToDictionary(pair => pair.First, pair => pair.Second);
				}

				private Expression Decline(Expression node)
				{
					Supported = false;
					return node;
				}

				public override Expression Visit(Expression node)
				{
					if (!Supported || node == null)
						return node;
					if (node is LambdaExpression or LabelExpression or TryExpression or InvocationExpression or LoopExpression)
						return Decline(node);
					return base.Visit(node);
				}

				protected override LabelTarget VisitLabelTarget(LabelTarget node)
					=> node == original.BreakLabel ? loop.BreakLabel : node == original.ContinueLabel ? loop.ContinueLabel : node;

				protected override Expression VisitParameter(ParameterExpression node)
					=> views.ContainsKey(node) ? Decline(node) : node;

				private static Expression Unbox(Expression e)
					=> e is UnaryExpression { NodeType: ExpressionType.Convert, Type: var to } cast && to == typeof(object)
						? cast.Operand : e;

				// A dynamically stored accumulator can be a table with an arithmetic
				// metamethod. Guard it once and only if every subsequent write stays numeric.
				private bool Numeric(Expression operand)
				{
					if (LuaEmit.IsLuaNumber(operand.Type))
						return true;
					if (operand is not ParameterExpression local || local.Type != typeof(object) || !original.IsOuterLocal(local))
						return false;
					if (numbers.Add(local))
						Guard = Expression.AndAlso(Guard, Expression.Call(typeof(ViewBody), nameof(IsNumber), null, local));
					return true;
				}

				private static bool IsNumber(object value) => value != null && LuaEmit.IsLuaNumber(value.GetType());

				protected override Expression VisitBinary(BinaryExpression node)
				{
					var result = (BinaryExpression)base.VisitBinary(node);
					if (node.NodeType == ExpressionType.Assign && node.Left is ParameterExpression target)
					{
						written.Add(target);
						if (!LuaEmit.IsLuaNumber(Unbox(result.Right).Type) && !(Binder(result.Right) is BinaryOperationBinder op
							&& op.Operation is ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply))
							nonNumeric.Add(target);
					}
					return result;
				}

				protected override Expression VisitMethodCall(MethodCallExpression node)
					=> node.Method.DeclaringType?.Assembly == typeof(Lua).Assembly ? base.VisitMethodCall(node) : Decline(node);

				private MemberExpression Property(Expression receiver, string name, bool write = false)
				{
					if (receiver is not ParameterExpression local || !views.TryGetValue(local, out var view))
						return null;
					var property = view.Type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
					// A host can give unsigned 64-bit values a different representation in Lua.
					if (property == null || property.PropertyType == typeof(ulong) || !(property.PropertyType.IsPrimitive || property.PropertyType == typeof(string))
						|| property.GetIndexParameters().Length != 0 || (write ? property.SetMethod : property.GetMethod)?.IsPublic != true)
						return null;
					return Expression.Property(view, property);
				}

				protected override Expression VisitDynamic(DynamicExpression node)
				{
					var args = node.Arguments;
					switch (Binder(node))
					{
						case GetMemberBinder read when Property(args[0], read.Name) is MemberExpression field:
							return Lua.EnsureType(field, typeof(object));
						case ConvertBinder conversion:
							var operand = Visit(args[0]);
							var simple = Unbox(operand);
							if (simple.Type == conversion.Type)
								return simple;
							return node.Update(new[] { operand }.Concat(args.Skip(1)));
						case Lua.LuaBinaryOperationBinder op:
							var left = Unbox(Visit(args[0]));
							var right = Unbox(Visit(args[1]));
							if (!Numeric(left) || !Numeric(right))
								return Decline(node);
							if (LuaEmit.IsLuaNumber(left.Type) && LuaEmit.IsLuaNumber(right.Type))
							{
								try
								{
									return Lua.EnsureType(LuaEmit.BinaryOperationExpression(op.Lua, op.Operation,
										left, left.Type, right, right.Type, false), node.Type);
								}
								catch (LuaEmitException)
								{
									return Decline(node);
								}
							}
							return node.Update(new[] { Lua.EnsureType(left, typeof(object)), Lua.EnsureType(right, typeof(object)) }.Concat(args.Skip(2)));
						default:
							return Decline(node);
					}
				}

				private bool PlainTable(ParameterExpression table)
				{
					if (!original.IsOuterLocal(table))
						return false;
					if (tables.Add(table))
						Guard = Expression.AndAlso(Guard, Expression.AndAlso(Expression.TypeEqual(table, typeof(LuaTable)),
							Expression.Equal(Expression.Property(Expression.Convert(table, typeof(LuaTable)), nameof(LuaTable.MetaTable)),
								Expression.Constant(null, typeof(LuaTable)))));
					return true;
				}

				private Expression Keep(Expression view)
				{
					var box = ExportValue(view, false, BoxTarget.TableValue);
					return binding.Wrap?.Invoke(box) ?? box;
				}

				// Only the two-argument standard library call as a statement. A local called table,
				// a replaced global, or a target with hooks can run arbitrary code, including creates.
				private Expression Append(DynamicExpression call)
				{
					var args = call.Arguments;
					if (Binder(call) is not Lua.LuaInvokeBinder { CallInfo: { ArgumentCount: 2 } }
						|| args[0] is not DynamicExpression insert || Binder(insert) is not GetMemberBinder { Name: "insert" }
						|| insert.Arguments[0] is not DynamicExpression library || Binder(library) is not GetMemberBinder { Name: "table" }
						|| library.Arguments[0] != original.Root.Environment
						|| args[1] is not ParameterExpression table || args[2] is not ParameterExpression row
						|| !views.TryGetValue(row, out var view) || !PlainTable(table))
						return null;

					tables.Add(original.Root.Environment);
					Guard = Expression.AndAlso(Guard, Expression.Call(typeof(LuaTable), nameof(LuaTable.HasStandardTableLibrary),
						null, original.Root.Environment));
					return Expression.Call(typeof(LuaTable.LuaFunctions), nameof(LuaTable.LuaFunctions.Append), null, table, Keep(view));
				}

				protected override Expression VisitBlock(BlockExpression node)
				{
					// DynamicSet saves the RHS before deciding whether the receiver is a Lua table.
					if (node.Variables.Count == 1 && node.Expressions.Count == 2
						&& node.Expressions[0] is BinaryExpression { NodeType: ExpressionType.Assign } temp
						&& temp.Left == node.Variables[0] && node.Expressions[1] is DynamicExpression store)
					{
						var args = store.Arguments;
						if (Binder(store) is SetMemberBinder write && Property(args[0], write.Name, true) is MemberExpression field
							&& args[1] is ConditionalExpression choice && choice.IfFalse == temp.Left)
						{
							var source = Unbox(Visit(temp.Right));
							if (source.Type == field.Type)
								return Expression.Block(node.Type, Expression.Assign(field, source), Expression.Default(node.Type));
						}
						if (Binder(store) is SetIndexBinder { CallInfo: { ArgumentCount: 1 } } && temp.Right is ParameterExpression table
							&& args[0] == temp.Left && args[2] is ConditionalExpression value
							&& value.IfFalse is ParameterExpression local && views.TryGetValue(local, out var view))
						{
							if (!PlainTable(table))
								return Decline(node);
							var index = Visit(args[1]);
							var kept = Keep(view);
							if (Unbox(index) is { Type: var type } key && type == typeof(int))
								return Expression.Call(Expression.Convert(table, typeof(LuaTable)), nameof(LuaTable.SetArrayValue),
									null, key, kept, Expression.Constant(false));
							return store.Update(new[] { table, index, kept }.Concat(args.Skip(3)));
						}
					}
					var expressions = new Expression[node.Expressions.Count];
					for (var i = 0; i < expressions.Length; i++)
					{
						var statement = node.Expressions[i];
						var unused = i < expressions.Length - 1 || node.Type == typeof(void);
						expressions[i] = (unused && statement is DynamicExpression call ? Append(call) : null) ?? Visit(statement);
					}
					return node.Update(node.Variables, expressions);
				}
			}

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
