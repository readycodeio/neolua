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
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Neo.IronLua
{
	#region -- class Parser -------------------------------------------------------------

	/// <summary>Internal parser code to generate te expression tree.</summary>
	internal static partial class Parser
	{
		private const string csReturnLabel = "#return";
		private const string csBreakLabel = "#break";
		private const string csContinueLabel = "#continue";
		private const string csEnv = "_ENV";
		private const string csArgListP = "#arglistP";
		private const string csArgList = "#arglist";
		private const string csClr = "clr";

		private static Expression GuardViewScope(Expression body)
			=> Expression.Block(
				Expression.Call(typeof(LuaThread), nameof(LuaThread.EnterViewScope), null),
				Expression.TryFinally(body, Expression.Call(typeof(LuaThread), nameof(LuaThread.LeaveViewScope), null)));

		internal static void GuardViewSuffix(List<Expression> block, int start)
		{
			if (start == block.Count)
				return;
			var body = Expression.Block(block.GetRange(start, block.Count - start));
			block.RemoveRange(start, block.Count - start);
			block.Add(GuardViewScope(body));
		}

		#region -- class Scope --------------------------------------------------------

		/// <summary>Scope, that builds a block.</summary>
		private class Scope
		{
			private readonly Scope parent;   // Parent-Scope, that is accessable
			// Shadowing changes lookup, but earlier bindings can still be captured by closures.
			private List<ParameterExpression> variables;
			private Dictionary<ParameterExpression, Type> structLocals;
			protected int? viewScopeStart;
			private HashSet<ParameterExpression> constLocals;
			private Dictionary<ParameterExpression, LuaType> typeAliases;
			private Dictionary<string, Expression> scopeVariables = null; // local variables and parameters
			private readonly List<Expression> block = new List<Expression>();  // Instructions in the current block
			private bool isBlockGenerated = false; // Is the block generated

			#region -- Ctor -----------------------------------------------------------------

			/// <summary>Creates the scope</summary>
			/// <param name="parent">parent-scope</param>
			public Scope(Scope parent)
			{
				this.parent = parent;
			} // ctor

			#endregion

			#region -- LookupParameter ------------------------------------------------------

			/// <summary>Creates a new variable in the current scope.</summary>
			/// <param name="type">Type of the variable</param>
			/// <param name="name">Name of the variable</param>
			/// <returns>The expression that represents the access to the variable.</returns>
			public ParameterExpression CreateLocal(Type type, string name)
			{
				if (!LuaStruct.IsStruct(type))
					return Expression.Variable(type, name);

				// The same annotation may receive a snapshot or a writable alias.
				// Check the declared type on assignment without copying a matching box.
				var local = Expression.Variable(typeof(object), name);
				(structLocals ??= new Dictionary<ParameterExpression, Type>()).Add(local, type);
				return local;
			}

			public Type GetStructType(ParameterExpression local)
				=> structLocals != null && structLocals.TryGetValue(local, out var type)
					? type : parent?.GetStructType(local);

			public ParameterExpression RegisterVariable(Type type, string sName)
				=> RegisterVariable(Expression.Variable(type, sName));

			/// <summary></summary>
			/// <param name="expr"></param>
			/// <returns></returns>
			public ParameterExpression RegisterVariable(ParameterExpression expr)
			{
				if (expr.Type.IsByRefLike)
					viewScopeStart ??= block.Count;
				(variables ??= new List<ParameterExpression>()).Add(expr);
				RegisterBinding(expr.Name, expr);
				return expr;
			} // proc RegisterVariable

			public void RegisterTypeAlias(ParameterExpression local, LuaType type)
				=> (typeAliases ??= new Dictionary<ParameterExpression, LuaType>()).Add(local, type);

			public LuaType GetTypeAlias(ParameterExpression local)
				=> typeAliases != null && typeAliases.TryGetValue(local, out var type)
					? type : parent?.GetTypeAlias(local);

			protected void RegisterBinding(string name, Expression expr)
			{
				if (scopeVariables is null)
					scopeVariables = new Dictionary<string, Expression>();
				scopeVariables[name] = expr;
			} // proc EnsureVariables

			/// <summary>Looks up the variable/parameter through the scopes.</summary>
			/// <param name="name">Name of the variable</param>
			/// <param name="token">Use site for capture diagnostics.</param>
			/// <returns>The access-expression for the variable, parameter or <c>null</c>, if it is not registered.</returns>
			public virtual Expression LookupExpression(string name, Token token)
			{
				// Lookup the current scope
				if (scopeVariables != null && scopeVariables.TryGetValue(name, out var p))
					return p;

				var outer = parent?.LookupExpression(name, token);
				if (this is LambdaScope && outer is ParameterExpression local)
				{
					if (Root.KnownBorrows.Contains(local))
						throw ParseError(token, $"Cannot capture the scoped borrow '{name}' in a function.");
					Root.Captures.Add(local);
				}
				if (this is LambdaScope && outer?.Type.IsByRefLike == true)
					throw ParseError(token, $"Cannot capture the scoped view '{name}' in a function.");
				return outer;
			} // func LookupParameter

			#endregion

			#region -- LookupLabel ----------------------------------------------------------

			/// <summary>Create a named label or look for an existing</summary>
			/// <param name="type">Returntype for the label</param>
			/// <param name="sName">Name for the label</param>
			/// <returns>Labeltarget</returns>
			public virtual LabelTarget LookupLabel(Type type, string sName)
				=> parent.LookupLabel(type, sName);

			private Dictionary<string, LabelTarget> labels;
			private List<(Token Name, LabelTarget Target, int Locals)> pendingGotos;
			private Stack<(int Statements, int Locals, ParameterExpression Close)> boundaries;

			private LabelTarget FindLabel(string name)
			{
				if (labels != null && labels.TryGetValue(name, out var label))
					return label;
				return this is LambdaScope ? null : parent.FindLabel(name);
			}

			internal static readonly DefaultExpression ClearBinding = Expression.Default(typeof(object));

			// After an unconditional assignment in the declaring block a
			// subsequent closure can only observe the new binding. Do not
			// split storage across a prior capture or a possible jump.
			public void RebindLocal(ParameterExpression local, Expression source)
			{
				if (labels != null || pendingGotos != null || variables?.Contains(local) != true
					|| !Root.BorrowLocals.Contains(local) || !Root.PossibleBorrows.Contains(local) || Root.Captures.Contains(local)
					|| GetStructType(local) != null)
					return;
				var next = RegisterVariable(typeof(object), local.Name);
				Root.BorrowLocals.Add(next);
				if (BorrowLowering.MayCarryLocation(source))
					Root.PossibleBorrows.Add(next);
				if (Root.KnownBorrows.Contains(source))
					Root.KnownBorrows.Add(next);
				// Move any live guard to the new slot. The prior binding is
				// unreachable and must not inhibit a later ordinary yield.
				var move = Expression.Assign(next, local);
				var clear = Expression.Assign(local, ClearBinding);
				AddExpression(move);
				AddExpression(clear);
				(Root.Rebindings ??= new()).Add((local, next, move, clear));
			}

			public void AddGoto(Token name)
			{
				var target = FindLabel(name.Value);
				if (target is null)
				{
					target = Expression.Label(name.Value);
					QueueGoto(name, target);
				}
				AddExpression(Expression.Goto(target));
			}

			private void QueueGoto(Token name, LabelTarget target)
			{
				pendingGotos ??= new List<(Token, LabelTarget, int)>();
				pendingGotos.Add((name, target, variables?.Count ?? 0));
			}

			// A view ends before cleanup of earlier bindings, but stays live
			// during later closers. Backward jumps unwind it in the same order.
			private void CloseViewScope(int firstStatement)
			{
				if (viewScopeStart is not int start || start < firstStatement)
					return;
				viewScopeStart = null;
				GuardViewSuffix(block, start);
			}

			private void MarkBoundary(ParameterExpression close = null)
				=> (boundaries ??= new Stack<(int, int, ParameterExpression)>()).Push((block.Count, variables?.Count ?? 0, close));

			public void RegisterClose(ParameterExpression local)
			{
				AddExpression(Expression.Call(typeof(LuaClose), nameof(LuaClose.Validate), null,
					Lua.EnsureType(local, typeof(object)), Expression.Constant(local.Name)));
				MarkBoundary(local); // Cleanup starts only after successful initialization and validation.
			}

			public void MarkConst(ParameterExpression local)
				=> (constLocals ??= new HashSet<ParameterExpression>()).Add(local);

			public bool IsConstLocal(ParameterExpression local)
				=> constLocals?.Contains(local) == true || parent?.IsConstLocal(local) == true;

			private static Expression WithCleanup(ParameterExpression local, List<ParameterExpression> locals, List<Expression> statements)
			{
				var value = Lua.EnsureType(local, typeof(object));
				var noError = Expression.Default(typeof(Exception));
				if (statements.Count == 0)
					return Expression.Call(typeof(LuaClose), nameof(LuaClose.Close), null, value, noError);

				var error = Expression.Variable(typeof(Exception));
				var caught = Expression.Parameter(typeof(Exception));
				// Observe the exception without catching it. This lets xpcall run its
				// message handler before the first finally starts closing resources.
				var filter = Expression.Block(Expression.Assign(error, caught), Expression.Constant(false));
				var cleanup = Expression.Call(typeof(LuaClose), nameof(LuaClose.Close), null, value, error);
				return Expression.Block(new[] { error },
					Expression.Assign(error, noError), // Reset on every iteration, including backward jumps.
					Expression.TryCatchFinally(Expression.Block(typeof(void), locals, statements), cleanup,
						Expression.Catch(caught, Expression.Empty(), filter)));
			}

			// Nest the suffixes in source order. A backward jump re-enters the locals
			// after its label with fresh storage and unwinds only the resources it exits.
			private void CloseScopes()
			{
				while (boundaries != null && boundaries.Count > 0)
				{
					var (start, firstLocal, close) = boundaries.Pop();
					var count = (variables?.Count ?? 0) - firstLocal;
					if (close == null && count == 0)
						continue;

					CloseViewScope(start);
					var statements = block.GetRange(start, block.Count - start);
					block.RemoveRange(start, statements.Count);
					// Keep later bindings inside the protected body so their
					// storage and suspension guards unwind before this closer.
					var locals = variables.GetRange(firstLocal, count);
					variables.RemoveRange(firstLocal, count);
					block.Add(close != null ? WithCleanup(close, locals, statements) : Expression.Block(locals, statements));
				}
				CloseViewScope(0);
			}

			public void FinishLabels()
			{
				CloseScopes();
				if (pendingGotos is null)
					return;
				foreach (var jump in pendingGotos)
				{
					if (this is LambdaScope)
						throw ParseError(jump.Name, $"No visible label '{jump.Name.Value}' for goto.");
					// Discard locals from the block we are leaving, then track the enclosing locals.
					parent.QueueGoto(jump.Name, jump.Target);
				}
			}

			public void AddLabel(Token name, bool atEnd)
			{
				if (FindLabel(name.Value) != null)
					throw ParseError(name, $"Label '{name.Value}' already defined.");

				if (atEnd)
					CloseScopes(); // A forward jump can skip all locals to reach a trailing label.

				LabelTarget target = null;
				if (pendingGotos != null)
				{
					// A forward jump can come from an already built inner block. Bind all
					// its expression-tree targets at the same position in this block.
					for (var i = pendingGotos.Count - 1; i >= 0; i--)
					{
						var jump = pendingGotos[i];
						if (jump.Name.Value != name.Value)
							continue;
						if (!atEnd && jump.Locals < (variables?.Count ?? 0))
							throw ParseError(jump.Name, $"Goto '{name.Value}' jumps into the scope of local '{variables[jump.Locals].Name}'.");
						target = jump.Target;
						AddExpression(Expression.Label(target));
						pendingGotos.RemoveAt(i);
					}
				}
				if (target is null)
					AddExpression(Expression.Label(target = Expression.Label(name.Value)));
				(labels ??= new Dictionary<string, LabelTarget>()).Add(name.Value, target);
				if (!atEnd)
					MarkBoundary();
			}

			#endregion

			#region -- Expression Block -----------------------------------------------------

			[Conditional("DEBUG")]
			private void CheckBlockGenerated()
			{
				if (isBlockGenerated)
					throw new InvalidOperationException();
			} // proc CheckBlockGenerated

			public void InsertExpression(int iIndex, Expression expr)
			{
				CheckBlockGenerated();
				block.Insert(iIndex, expr);
			} // proc AddExpression

			public void AddExpression(Expression expr)
			{
				CheckBlockGenerated();
				block.Add(expr);
			} // proc AddExpression

			/// <summary>Close the expression block and return it.</summary>
			public virtual Expression ExpressionBlock
			{
				get
				{
					CheckBlockGenerated();
					isBlockGenerated = true;

					if (block.Count == 0)
						return Expression.Empty();
					else
					{
						var variables = Variables;
						if (variables.Length == 0)
							return Expression.Block(block);
						else if (ExpressionBlockType is null)
							return Expression.Block(variables, block);
						else
							return Expression.Block(ExpressionBlockType, variables, block);
					}
				}
			} // func ExpressionBlock

			public Type ExpressionBlockType { get; set; }
			public bool ExistExpressions => block.Count > 0;

			public Expression SimpleLoopBody()
				=> Root.References == null && variables.Count == 1 ? Expression.Block(block) : null;

			// Walk outwards until we reach the first declaration. A computed
			// view is borrowed only for this scope. Never assume a computed
			// receiver is independent of longer-lived storage.
			public bool CanStoreView(Expression receiver, Expression value)
			{
				for (var current = this; current != null; current = current.parent)
				{
					if (current.scopeVariables?.ContainsValue(receiver) == true)
						return true;
					if (value is not ParameterExpression || current.scopeVariables?.ContainsValue(value) == true)
						return false;
				}
				return false;
			}

			public bool IsUpvalue(ParameterExpression local)
				=> scopeVariables?.ContainsValue(local) != true
					&& (this is LambdaScope || parent.IsUpvalue(local));

			public bool IsOuterLocal(ParameterExpression local)
				=> parent != null && (parent.scopeVariables?.ContainsValue(local) == true || parent.IsOuterLocal(local));

			#endregion

			/// <summary>Access to the Lua-Binders</summary>
			public virtual Lua Runtime => parent.Runtime;
			public GlobalScope Root => this as GlobalScope ?? parent.Root;

			public ParameterExpression AddressOf(ParameterExpression local)
			{
				Root.WriteLocal(local);
				return (Root.References ??= new ReferenceLocals(Root)).Address(local, GetStructType(local) ?? local.Type);
			}

			public void RegisterCandidate(ParameterExpression local)
			{
				// Only the optimization pass is optional. Binding a view, a delegate
				// or an address-taken local still needs its normal storage rules.
				var root = Root;
				if (root.Options.EnableLocalInference)
					(root.Inference ??= new LocalInference()).Register(local);
			}

			public Expression ConversionInput(BinaryExpression assignment)
				=> Root.AssignmentInputs?.GetValueOrDefault(assignment);

			public void RecordConversion(BinaryExpression assignment, Expression input)
				=> (Root.AssignmentInputs ??= new Dictionary<BinaryExpression, Expression>()).Add(assignment, input);

			public int?[] FindAliases(List<Expression> arguments)
				=> Root.References?.FindAliases(arguments);

			public Expression Module => Root.ModuleValue;

			public Expression RecordCall(Token position)
			{
				var scope = this;
				while (scope is not LambdaScope)
					scope = scope.parent;
				var frame = ((LambdaScope)scope).CallFrame ??= Expression.Variable(typeof(LuaCallFrame), "#frame");
				return Expression.Assign(Expression.Field(frame, nameof(LuaCallFrame.Line)), Expression.Constant(position.Start.Line));
			}

			public Expression BindMember(Func<LuaMemberAccess, Expression> bind)
				=> LuaMemberAccess.Bind(Root.ModuleParameter == null ? null : Root.AccessTest, bind, Root.GetModule);
			/// <summary>Emit-Debug-Information</summary>
			public virtual LuaDebugLevel EmitDebug => parent.EmitDebug;
			/// <summary>Options</summary>
			public virtual LuaCompileOptions Options => parent.Options;
			/// <summary>Only a call argument can end with a type annotation.</summary>
			public bool ParsingArgument { get; set; }
			/// <summary>DebugInfo on expression level</summary>
			public bool EmitExpressionDebug => (EmitDebug & LuaDebugLevel.Expression) != 0;
			/// <summary>Return type of the current Lambda-Scope</summary>
			public virtual Type ReturnType => parent.ReturnType;
			public virtual Type StructReturnType => parent.StructReturnType;
			public virtual bool ReturnsCallbackObject => parent.ReturnsCallbackObject;
			/// <summary></summary>
			public ParameterExpression[] Variables => variables?.ToArray() ?? Array.Empty<ParameterExpression>();

			public virtual bool ActivateRethrow => parent != null && parent.ActivateRethrow;
		} // class Scope

		#endregion

		#region -- class LoopScope ----------------------------------------------------

		/// <summary>Scope that represents the loop content.</summary>
		private sealed class LoopScope : Scope
		{
			private readonly LabelTarget continueLabel = Expression.Label(csContinueLabel);
			private readonly LabelTarget breakLabel = Expression.Label(csBreakLabel);

			#region -- Ctor -----------------------------------------------------------------

			/// <summary>Scope that represents the loop content.</summary>
			/// <param name="parent"></param>
			public LoopScope(Scope parent)
				: base(parent)
			{
			} // ctor

			#endregion

			#region -- LookupLabel ----------------------------------------------------------

			/// <summary>Creates or lookup the label</summary>
			/// <param name="type">Type of the label. Is ignored on std. labels.</param>
			/// <param name="name">Name of the label.</param>
			/// <returns>LabelTarget</returns>
			public override LabelTarget LookupLabel(Type type, string name)
			{
				switch (name)
				{
					case csBreakLabel:
						return breakLabel;
					case csContinueLabel:
						return continueLabel;
					default:
						return base.LookupLabel(type, name);
				}
			} // func LookupLabel

			#endregion

			/// <summary>Default break position.</summary>
			public LabelTarget BreakLabel => breakLabel;
			/// <summary>Default continue position.</summary>
			public LabelTarget ContinueLabel => continueLabel;
		} // class LambdaScope

		#endregion

		#region -- class LambdaScope --------------------------------------------------

		/// <summary>Lambda-Scope with labels and parameters.</summary>
		private class LambdaScope : Scope
		{
#if DEBUG
			private bool isReturnLabelUsed = false;
#endif
			private LabelTarget returnLabel;
			private Expression returnDefaultValue;
			internal ParameterExpression CallFrame;

			#region -- Ctor -----------------------------------------------------------------

			/// <summary>Creates the lambda-scope, that manages labels and arguments.</summary>
			/// <param name="parent"></param>
			/// <param name="returnType"></param>
			/// <param name="returnDefaultValue"></param>
			public LambdaScope(Scope parent, Type returnType = null, Expression returnDefaultValue = null)
				: base(parent)
			{
				if (returnType != null)
					ResetReturnLabel(returnType, returnDefaultValue);
			} // ctor

			#endregion

			#region -- RegisterParameter, LookupParameter -----------------------------------

			/// <summary>Registers arguments for the function.</summary>
			/// <param name="type">Type of the argument</param>
			/// <param name="name">Name of the argument</param>
			/// <returns>Access to the argument</returns>
			public ParameterExpression RegisterParameter(Type type, string name)
			{
				if (type.IsByRefLike || type.IsByRef && type.GetElementType().IsByRefLike)
					viewScopeStart = 0;
				var parameter = Expression.Parameter(type, name);
				RegisterBinding(name, parameter);
				return parameter;
			}

			#endregion

			#region -- LookupLabel ----------------------------------------------------------

			public override LabelTarget LookupLabel(Type type, string name)
			{
				if (name == csReturnLabel)
					return returnLabel;
				return null;
			} // func LookupLabel

			#endregion

			public void ResetReturnLabel(Type returnType, Expression returnDefaultValue)
			{
#if DEBUG
				if (isReturnLabelUsed)
					throw new InvalidOperationException("Reset is not allowed after expressions added.");
#endif
				this.returnLabel = Expression.Label(returnType, csReturnLabel);
				this.returnDefaultValue = returnDefaultValue;
			} // proc ResetReturnLabel

			public override Expression ExpressionBlock
			{
				get
				{
					AddExpression(Expression.Label(returnLabel, returnDefaultValue is null ? Expression.Default(returnLabel.Type) : returnDefaultValue));
					return base.ExpressionBlock;
				}
			} // prop ExpressionBlock

			public LabelTarget ReturnLabel
			{
				get
				{
#if DEBUG
					isReturnLabelUsed = true;
#endif
					return returnLabel;
				}
			} // prop ReturnLabel

			public override Type ReturnType => returnLabel.Type;
			public override Type StructReturnType => structReturnType;
			public override bool ReturnsCallbackObject => objectCallback;
			private bool objectCallback;

			public void SetObjectCallback()
			{
				objectCallback = true;
				ResetReturnLabel(typeof(object), Expression.Convert(Expression.Property(null, Lua.ResultEmptyPropertyInfo), typeof(object)));
			}
			private Type structReturnType;

			public void SetLuaReturnType(Type type)
			{
				if (LuaStruct.IsStruct(type))
				{
					structReturnType = type;
					ResetReturnLabel(typeof(object), Lua.EnsureType(Expression.Default(type), typeof(object)));
				}
				else
					ResetReturnLabel(type, null);
			}

			public ParameterExpression RegisterLuaParameter(Type type, Token name)
			{
				if (!LuaStruct.IsStruct(type))
					return RegisterParameter(type, name.Value);

				var local = CreateLocal(type, name.Value);
				RegisterBinding(name.Value, local);
				AddExpression(AssignLocal(this, name, local, local));
				return local;
			}
		} // class LambdaScope

		#endregion

		#region -- class GlobalScope --------------------------------------------------

		/// <summary>Global parse-scope.</summary>
		private sealed class GlobalScope : LambdaScope
		{
			private readonly Lua runtime;
			private readonly LuaCompileOptions options;
			private readonly LuaDebugLevel debug;

			/// <summary>Global parse-scope</summary>
			/// <param name="runtime">Runtime and binder of the global scope.</param>
			/// <param name="options"></param>
			/// <param name="returnType"></param>
			/// <param name="returnDefaultValue"></param>
			public GlobalScope(Lua runtime, LuaCompileOptions options, Type returnType, Expression returnDefaultValue)
				: base(null, returnType, returnDefaultValue)
			{
				this.runtime = runtime;
				this.options = options;
				this.debug = options.DebugEngine is null ? LuaDebugLevel.None : options.DebugEngine.Level;
			} // ctor

			/// <summary>Access to the binders</summary>
			public override Lua Runtime => runtime;
			internal Expression ModuleParameter { get; set; }
			internal ReferenceLocals References { get; set; }
			internal LocalInference Inference { get; set; }
			internal ParameterExpression Environment { get; set; }

			internal ImportBindings Imports;
			internal Dictionary<ParameterExpression, Token> ImportedLocals;

			internal void WriteLocal(ParameterExpression local)
			{
				if (local == Environment)
					Imports?.Write(csEnv);
				if (ImportedLocals != null && ImportedLocals.TryGetValue(local, out var declaration)
					&& Imports.DynamicLocals.Add(declaration))
					throw new RebindImport();
			}

			internal HashSet<ParameterExpression> BorrowLocals { get; } = new();
			internal HashSet<ParameterExpression> ObjectLocals { get; } = new();
			internal List<(ParameterExpression Prior, ParameterExpression Next, Expression Move, Expression Clear)> Rebindings;
			internal HashSet<ParameterExpression> Rebound { get; } = new();
			internal HashSet<ParameterExpression> PossibleBorrows { get; } = new();
			internal HashSet<ParameterExpression> Captures { get; } = new();
			internal Dictionary<ParameterExpression, Type> Declared { get; } = new();
			internal HashSet<ParameterExpression> AssignmentTemps { get; set; }
			internal bool HasViewAccess { get; set; }
			internal bool HasViewReceivers { get; set; }
			internal HashSet<Expression> Iterators { get; } = new();
			internal HashSet<Expression> KnownBorrows { get; } = new();
			internal Dictionary<BinaryExpression, Expression> AssignmentInputs { get; set; }
			private Dictionary<Assembly, ParameterExpression> accessTests;
			private ParameterExpression moduleLocal;
			private Func<Expression> getModule;
			internal Func<Expression> GetModule => getModule ??= () => ModuleValue;

			internal Expression ModuleValue
			{
				get
				{
					if (ModuleParameter == null)
						return null;
					moduleLocal ??= Expression.Variable(typeof(ModuleSlot<Assembly>), "#identity");
					return Expression.Field(moduleLocal, nameof(ModuleSlot<Assembly>.Value));
				}
			}

			// A chunk can run under different modules. Compute each required grant once
			// per run, so loops and escaped callbacks only read the captured Boolean.
			internal Expression AccessTest(Assembly owner)
			{
				accessTests ??= new(ReferenceEqualityComparer.Instance);
				if (!accessTests.TryGetValue(owner, out var granted))
				{
					granted = Expression.Variable(typeof(ModuleSlot<bool>), "#internal");
					accessTests.Add(owner, granted);
				}
				return Expression.Field(granted, nameof(ModuleSlot<bool>.Value));
			}

			public override Expression ExpressionBlock
			{
				get
				{
					var body = base.ExpressionBlock;
					if (moduleLocal == null && accessTests == null)
						return body;
					var locals = new List<ParameterExpression>();
					var checks = new List<Expression>();
					void Initialize(ParameterExpression local, Expression value)
					{
						locals.Add(local);
						checks.Add(Expression.Assign(local, Expression.New(local.Type.GetConstructor(new[] { value.Type }), value)));
					}
					if (moduleLocal != null)
						Initialize(moduleLocal, ModuleParameter);
					if (accessTests != null)
						foreach (var pair in accessTests)
							Initialize(pair.Value, Expression.Call(typeof(LuaMemberAccess), nameof(LuaMemberAccess.HasInternals), null,
								Expression.Constant(pair.Key, typeof(Assembly)), ModuleParameter));
					// Keep captures in the script's existing scope. An extra nested block
					// would create a second closure array for every captured module.
					var block = (BlockExpression)body;
					return Expression.Block(locals.Concat(block.Variables), checks.Concat(block.Expressions));
				}
			}

			/// <summary>Emit-Debug-Information</summary>
			public override LuaDebugLevel EmitDebug => debug;
			/// <summary>Options</summary>
			public override LuaCompileOptions Options => options;
		} // class GlobalScope

		#endregion

		#region -- class CatchScope ---------------------------------------------------

		/// <summary></summary>
		private sealed class CatchScope : Scope
		{
			public CatchScope(Scope parent, ParameterExpression exceptionVariable)
				: base(parent)
			{
				ExceptionVariable = exceptionVariable;
			} // ctor

			public override Expression LookupExpression(string name, Token token)
			{
				if (name == ExceptionVariable.Name)
					return ExceptionVariable;
				return base.LookupExpression(name, token);
			} // func LookupExpression

			public ParameterExpression ExceptionVariable { get; private set; }

			public override bool ActivateRethrow => true;
        } // class CatchScope

		#endregion

		#region -- enum InvokeResult --------------------------------------------------

		public enum InvokeResult
		{
			None,
			Object,
			LuaResult,
			SingleAssignment
		} // enum GenerateResult

		#endregion

		#region -- class ArgumentsList ------------------------------------------------

		/// <summary>Class to hold arguments.</summary>
		private sealed class ArgumentsList
		{
			private readonly List<Expression> arguments = new List<Expression>();
			private readonly List<string> names = new List<string>();

			private Lazy<CallInfo> callInfo;

			public ArgumentsList(params Expression[] expr)
			{
				arguments.AddRange(expr);

				callInfo = new Lazy<CallInfo>(() => new CallInfo(arguments.Count, names));
			} // ctor

			public void AddPositionalArgument(Token position, Expression expr)
			{
				if (callInfo.IsValueCreated)
					throw new InvalidOperationException("internal: no manipulation after CallInfo creation.");

				if (names.Count > 0)
					throw ParseError(position, Properties.Resources.rsParseInvalidArgList);

				arguments.Add(expr);
			} // proc AddArgument

			public void AddNamedArgument(Token name, Expression expr)
			{
				if (callInfo.IsValueCreated)
					throw new InvalidOperationException("internal: no manipulation after CallInfo creation.");

				names.Add(name.Value);
				arguments.Add(expr);
			} // proc AddArgument

			// Match BindParameter without freezing CallInfo while parsing the list.
			public ParameterInfo NextParameter(ParameterInfo[] parameters, Token name)
			{
				if (name == null)
					return names.Count == 0 && Count < parameters.Length ? parameters[Count] : null;

				var positional = Count - names.Count;
				if (positional >= parameters.Length || names.Contains(name.Value))
					return null;
				return Array.Find(parameters, p => p.Position >= positional && p.Name == name.Value);
			}

			public void WrapArgument(int index, bool emitExpressionDebug, Token position)
			{
				arguments[index] = WrapDebugInfo(emitExpressionDebug, true, position, position, arguments[index]);
			} // proc WrapArgument

			public Expression[] Expressions
				=> arguments.ToArray();

			public CallInfo CallInfo
				=> callInfo.Value;

			public bool RequiresDynamicBinding { get; private set; }
			public int?[] Aliases { get; private set; }
			public Type[] Annotations { get; private set; }

			// Resolve local identity before debug information wraps the final argument.
			public void ResolveArguments(Scope scope, List<(int Index, Type Type)> annotations)
			{
				var hasReferences = arguments.Exists(static arg => arg.Type == typeof(LuaReference));
				if (hasReferences)
					Aliases = scope.FindAliases(arguments);
				if (annotations != null)
				{
					Annotations = new Type[arguments.Count];
					foreach (var (index, type) in annotations)
						Annotations[index] = type;
				}
				RequiresDynamicBinding = hasReferences || annotations != null;
			}

			public void TrackViews(ref TemporaryViews views)
			{
				for (var i = 0; i < arguments.Count; i++)
					arguments[i] = views.Track(arguments[i]);
			}

			public int Count
				=> arguments.Count;
		} // class ArgumentsList

		#endregion

		#region -- class PrefixMemberInfo ---------------------------------------------

		// Keep operand evaluation in its original order, including short-circuit
		// expressions. The first completed temporary starts the guard. A yield
		// while computing its initializer is still legal.
		internal struct TemporaryViews
		{
			private ParameterExpression active;

			public Expression Track(Expression value)
			{
				if (value == null || !value.Type.IsByRefLike || value is ParameterExpression)
					return value;
				// A field chain rooted in a live view already has its guard.
				// Materializing a temporary would also lose a ref parent's address.
				var root = value;
				while (root is MemberExpression { Member: FieldInfo } field && field.Expression?.Type.IsByRefLike == true)
					root = field.Expression;
				if (root is ParameterExpression)
					return value;
				active ??= Expression.Variable(typeof(bool), "#viewActive");
				var temp = Expression.Variable(value.Type, "#view");
				return Expression.Block(new[] { temp },
					Expression.Assign(temp, value),
					Expression.IfThen(Expression.Not(active), Expression.Block(
						Expression.Call(typeof(LuaThread), nameof(LuaThread.EnterViewScope), null),
						Expression.Assign(active, Expression.Constant(true)))),
					temp);
			}

			public Expression Guard(Expression body)
				=> active == null ? body : Expression.Block(new[] { active },
					Expression.Assign(active, Expression.Constant(false)),
					Expression.TryFinally(body, Expression.IfThen(active,
						Expression.Call(typeof(LuaThread), nameof(LuaThread.LeaveViewScope), null))));
		}

		/// <summary>Mini-Parse-Tree for resolve of prefix expressions</summary>
		private class PrefixMemberInfo
		{
			public PrefixMemberInfo(Token position, Expression instance, string sMember, Expression[] indices, ArgumentsList arguments)
			{
				Position = position;
				Instance = instance;
				Member = sMember;
				Indices = indices;
				Arguments = arguments;
			} // ctor

			private MethodInfo closedMethod;

			// The dynamic method-group path returns object and cannot carry a stack-only
			// result. Bind an exact, public instance method when no arguments need ranking.
			// Keep extension methods, module-dependent and ambiguous groups on that path.
			private MethodInfo ParameterlessDefinition(int arity)
			{
				var receiver = Instance.Type;
				if (!receiver.IsVisible || receiver.IsValueType || LuaEmit.IsDynamicType(receiver)
					|| LuaEmit.NeedsInterfaceDispatch(receiver, Member))
					return null;

				MethodInfo match = null;
				foreach (var member in LuaType.GetType(receiver).EnumerateMembers<MemberInfo>(
					LuaMethodEnumerate.Typed, Member, false, LuaMemberAccess.All))
				{
					if (member is not MethodInfo method)
						return null;
					if (method.IsStatic || !method.IsGenericMethodDefinition || method.GetGenericArguments().Length != arity
						|| method.GetParameters().Length != 0)
						continue;
					if (match != null || !LuaMemberAccess.CanAccess(method, null) || method.ReturnType.IsByRef
						|| method.ReturnType.IsPointer || method.ReturnType.IsFunctionPointer)
						return null;
					match = method;
				}
				return match;
			}

			// Direct reads support [LuaProperty]. An explicit instance call must
			// use a colon. Dot calls and saved groups still require a supplied receiver.
			public bool TryBindGeneric(Scope scope, ILuaLexer code, Expression[] indices, bool callable)
			{
				if (closedMethod != null || Arguments != null || Indices != null || Member == null
					|| !scope.Options.ClrEnabled || scope.Options.GetType() != typeof(LuaCompileOptions) || scope.Options.DynamicSandbox != null)
					return false;

				var global = Instance == scope.Root.Environment && !MethodMember;
				MethodInfo method;
				if (global)
				{
					method = scope.Options.GetGlobalMethod(Member);
					if (method == null || scope.Root.Imports == null || !scope.Root.Imports.Read(csEnv) || !scope.Root.Imports.Read(Member))
						return false;
				}
				else
				{
					if (MethodMember ? code.Current.Typ != LuaToken.BracketOpen || code.LookAhead.Typ != LuaToken.BracketClose : callable)
						return false;
					method = ParameterlessDefinition(indices.Length);
					if (method == null || !MethodMember && !LuaEmit.IsPropertyMethod(method))
						return false;
				}

				var types = new Type[indices.Length];
				for (int i = 0; i < indices.Length; i++)
				{
					var index = UnwrapTypeReference(indices[i]);
					if (scope.Root.Imports != null && index is DynamicExpression read && read.Arguments[0] == scope.Root.Environment
						&& (read.Binder is LuaModuleBinder wrapped ? wrapped.Binder : read.Binder) is Lua.LuaGetMemberBinder alias)
						types[i] = scope.Root.Imports.Read(csEnv) && scope.Root.Imports.Read(alias.Name) ? scope.Options.ResolveTypeName?.Invoke(alias.Name) : null;
					else
						types[i] = ResolveTypeReference(index)?.Type;
					if (types[i]?.IsVisible != true || !global && types[i].IsByRefLike)
						return false;
				}

				try
				{
					closedMethod = method.MakeGenericMethod(types);
				}
				catch (ArgumentException error)
				{
					if (!global)
						return false;
					throw ParseError(Position, $"Cannot bind '{Member}': {error.Message}");
				}
				if (FetchToken(LuaToken.BracketOpen, code, true) != null)
				{
					FetchToken(LuaToken.BracketClose, code);
					Arguments = new ArgumentsList();
				}
				else if (!LuaEmit.IsPropertyMethod(closedMethod))
					throw ParseError(Position, "function arguments expected");
				return true;
			}

			// A temporary receiver or argument can survive a yield in a later
			// argument, or a call back into Lua from the CLR operation itself.
			private TemporaryViews TrackViews()
			{
				var views = new TemporaryViews();
				if (Member != null || Arguments != null || Indices != null)
					Instance = views.Track(Instance);
				Arguments?.TrackViews(ref views);
				if (Indices != null)
					for (var i = 0; i < Indices.Length; i++)
						Indices[i] = views.Track(Indices[i]);
				return views;
			}

			public Expression GenerateSet(Scope scope, Expression exprToSet)
			{
				if (closedMethod != null)
					throw ParseError(Position, Properties.Resources.rsParseExpressionNotAssignable);
				if (Instance?.Type.IsByRefLike == true)
					scope.Root.HasViewReceivers = true;
				var views = TrackViews();
				Expression expr;
				if (Instance != null && Member is null && Indices != null && Arguments is null)
					expr = IndexSetExpression(scope, Position, Instance, Indices, exprToSet);
				else if (Instance != null && Member != null && Indices is null && Arguments is null)
					expr = MemberSetExpression(scope, Position, Instance, Member, MethodMember, exprToSet);
				else if (Instance != null && Member is null && Indices is null && Arguments is null && Instance is ParameterExpression)
				{
					expr = AssignLocal(scope, Position, (ParameterExpression)Instance, exprToSet);
				}
				else
					throw ParseError(Position, Properties.Resources.rsParseExpressionNotAssignable);

				if (Instance.Type.IsByRefLike && (Member != null || Indices != null)
					&& (exprToSet.Type.IsByRefLike || Indices?.Any(i => i.Type.IsByRefLike) == true))
					new ViewReceiver(scope, Position, Instance).Visit(expr);
				return views.Guard(expr);
			} // func GenerateSet

			// A direct static method call can bind scoped views without boxing them.
			// Keep member reads (including delegate properties) on the normal dot path.
			public void SetCall(Scope scope, ArgumentsList arguments)
			{
				bool BindStaticMethod(LuaType type)
				{
					var members = type.EnumerateMembers<MemberInfo>(LuaMethodEnumerate.Static, Member, false, LuaMemberAccess.All);
					if (Instance is ConstantExpression)
						return members.FirstOrDefault() is null or MethodInfo;

					// Ordinary clr paths resolve at runtime. Only a scoped argument or
					// return value requires a typed call instead of the dynamic binder.
					var hasView = arguments.Expressions.Any(arg => arg.Type.IsByRefLike);
					return members.OfType<MethodInfo>().Any(m => hasView || m.ReturnType.IsByRefLike);
				}

				if (Member == null && Arguments == null && Indices == null && Instance is ParameterExpression local
					&& scope.GetTypeAlias(local) is LuaType { Type: { IsVisible: false } } alias)
					Instance = Expression.Constant(alias); // The constructor checks visibility for the calling module.
				else if (Member != null && !MethodMember && Arguments == null && Indices == null
					&& scope.Options.GetType() == typeof(LuaCompileOptions) && scope.Options.DynamicSandbox == null
					&& ResolveTypeReference(Instance) is LuaType type && LuaMemberAccess.CanAccess(type.Type, LuaMemberAccess.All) && BindStaticMethod(type))
					Instance = Expression.Constant(type);
				else
					GenerateGet(scope, InvokeResult.Object, LuaMemberRead.Callable);
				Arguments = arguments;
			}

			public Expression GenerateGet(Scope scope, InvokeResult result, LuaMemberRead read = LuaMemberRead.Value)
			{
				if (Instance?.Type.IsByRefLike == true)
					scope.Root.HasViewReceivers = true;
				var views = TrackViews();
				var receiver = Instance?.Type.IsByRefLike == true
					&& (Indices?.Any(i => i.Type.IsByRefLike) == true || Arguments?.Expressions.Any(a => a.Type.IsByRefLike) == true)
					? Instance : null;
				var debugOperation = false;
				void MarkReceiver()
				{
					if (!scope.EmitExpressionDebug)
						return;
					// Wrapping a receiver in a temporary loses a view variable's
					// address or hides the type alias used for static binding.
					if ((Instance is ParameterExpression && Instance.Type.IsByRefLike)
						|| (Arguments != null && Instance is ConstantExpression { Value: LuaType }))
						debugOperation = true;
					else
						Instance = WrapDebugInfo(true, true, Position, Position, Instance);
				}

				if (closedMethod != null)
				{
					var target = closedMethod.IsStatic ? null : Instance == scope.Root.Environment
						? Expression.Convert(Instance, closedMethod.DeclaringType) : Instance;
					Instance = EnsureInvokeResult(scope, Position, Expression.Call(target, closedMethod), result, target, Member);
					if (Arguments == null && (result == InvokeResult.Object || read == LuaMemberRead.SingleValue))
						Instance = LuaEmit.SinglePropertyResult(Instance, closedMethod.ReturnType);
					closedMethod = null;
					MethodMember = false;
					Arguments = null;
					Member = null;
				}
				else if (Instance != null && Member is null && Indices != null && Arguments is null)
				{
					if (Indices.Length > 0)
					{
						// First the arguments are pushed on the stack, and later comes the call, so we wrap the last parameter
						Indices[Indices.Length - 1] = WrapDebugInfo(scope.EmitExpressionDebug, true, Position, Position, Indices[Indices.Length - 1]); // Let the type as it is
					}

					Instance = IndexGetExpression(scope, Position, Instance, Indices, result == InvokeResult.Object || read == LuaMemberRead.SingleValue);
					Indices = null;
				}
				else if (Instance != null && Member != null && Indices is null && Arguments is null && !MethodMember)
				{
					// Convert the member to an instance
					MarkReceiver();
					if (result == InvokeResult.Object && read == LuaMemberRead.Value)
						read = LuaMemberRead.SingleValue;
					Instance = MemberGetExpression(scope, Position, Instance, Member, read);
					Member = null;
					MethodMember = false;
				}
				else if (Instance != null && Member is null && Indices is null && Arguments is null)
				{
					// Preserve the variable itself for assignments, but expose a known type to static calls.
					if (Instance is ParameterExpression local && scope.GetTypeAlias(local) is LuaType alias && alias.Type?.IsVisible != false)
						Instance = Expression.Constant(alias);
				}
				else if (Instance != null && (Indices is null || GenericSelf != null) && (Arguments != null || MethodMember))
				{
					if (Arguments is null)
						throw ParseError(Position, "function arguments expected");
					if (Arguments.Count > 0)
					{
						// First the arguments are pushed on the stack, and later comes the call, so we wrap the last parameter
						Arguments.WrapArgument(Arguments.Count - 1, scope.EmitExpressionDebug, Position); // Let the type as it is
					}
					else
						MarkReceiver();

					if (GenericSelf != null)
					{
						// r:M[T](x) reads r.M[T] and passes r first. Evaluate r once,
						// before type arguments and ordinary arguments.
						var self = GenericSelf;
						var group = MemberGetExpression(scope, Position, self, Member, LuaMemberRead.IndexedCall);
						var selected = IndexGetExpression(scope, Position, group, Indices, true);
						var call = InvokeExpression(scope, Position, selected, result, Arguments, true);
						if (self.Type.IsAssignableFrom(typeof(LuaType)))
							call = Expression.Condition(Expression.TypeIs(self, typeof(LuaType)),
								Lua.ThrowExpression("Use a dot to call a static method.", call.Type), call);
						Instance = Expression.Block(new[] { self }, Expression.Assign(self, Instance), call);
						GenericSelf = null;
						Indices = null;
					}
					else if (String.IsNullOrEmpty(Member))
						Instance = InvokeExpression(scope, Position, Instance, result, Arguments, true);
					else
						Instance = InvokeMemberExpression(scope, Position, Instance, Member, MethodMember, result, Arguments);

					Member = null;
					MethodMember = false;
					Arguments = null;
				}
				else
					throw ParseError(Position, Properties.Resources.rsParseExpressionNoResult);

				if (receiver != null)
					new ViewReceiver(scope, Position, receiver).Visit(Instance);
				if (debugOperation)
					Instance = WrapDebugInfo(true, false, Position, Position, Instance);
				Instance = views.Guard(Instance);
				return Instance;
			} // func GenerateGet

			public void SetMember(Token tMember, bool lMethod)
			{
				Position = tMember;
				MethodMember = lMethod;
				Member = tMember.Value;
			} // proc SetMember

			public Token Position { get; set; }
			public Expression Instance { get; set; }
			public string Member { get; private set; }
			public bool MethodMember { get; private set; }
			public ParameterExpression GenericSelf { get; set; }

			public ArgumentsList MethodArguments(Expression argument)
				=> GenericSelf == null ? new ArgumentsList(argument) : new ArgumentsList(GenericSelf, argument);

			public Expression[] Indices { get; set; }
			public ArgumentsList Arguments { get; set; }
		} // class PrefixMemberInfo

		#endregion

		#region -- Parse Chunk, Block -------------------------------------------------

		/// <summary>Parses the chunk to an function.</summary>
		/// <param name="runtime">Binder</param>
		/// <param name="options">Compile options for the script.</param>
		/// <param name="hasEnvironment">Bind the initial _ENV to the chunk environment.</param>
		/// <param name="code">Lexer for the code.</param>
		/// <param name="typeDelegate">Type for the delegate. <c>null</c>, for an automatic type</param>
		/// <param name="returnType">Defines the return type of the chunk.</param>
		/// <param name="args">Arguments of the function.</param>
		/// <returns>Expression-Tree for the code.</returns>
		public static LambdaExpression ParseChunk(Lua runtime, LuaCompileOptions options, bool hasEnvironment, ILuaLexer code, Type typeDelegate, Type returnType, IEnumerable<KeyValuePair<string, Type>> args)
		{
			if (!options.ClrEnabled || code is not LuaLexer
				|| !options.HasGlobalMethods && options.ResolveTypeName == null && options.ResolveEnumerator == null
					&& args?.Any(a => a.Value != typeof(object)) != true
				|| options.DynamicSandbox != null || options.GetType() != typeof(LuaCompileOptions))
				return Parse(null, code);

			// A write can invalidate an earlier binding, including one in a closure.
			// Retain consumed tokens for that case without reading the whole input ahead.
			var tokens = new List<Token>();
			IEnumerable<Token> Read()
			{
				foreach (var saved in tokens)
					yield return saved;
				if (code.Current == null)
					code.Next();
				while (code.Current.Typ != LuaToken.Eof)
				{
					var token = code.Current;
					tokens.Add(token);
					code.Next();
					yield return token;
				}
				yield return code.Current;
			}

			var imports = new ImportBindings();
			while (true)
			{
				using var source = new LuaLexer(Read().GetEnumerator());
				try { return Parse(imports, source); }
				catch (RebindImport) { imports.Reads.Clear(); }
			}

			LambdaExpression Parse(ImportBindings bindings, ILuaLexer source)
				=> ParseChunkCore(runtime, options, hasEnvironment, source, typeDelegate, returnType, args, bindings);
		}

		private sealed class RebindImport : Exception { }

		// Each retry permanently excludes at least one global name or one specific
		// local declaration. Shadowed locals and unrelated fields are independent.
		private sealed class ImportBindings
		{
			internal readonly HashSet<Token> DynamicLocals = new();
			internal readonly HashSet<string> Reads = new(StringComparer.Ordinal);
			private readonly HashSet<string> writes = new(StringComparer.Ordinal);

			internal bool Read(string name)
			{
				if (writes.Contains(name))
					return false;
				Reads.Add(name);
				return true;
			}

			internal void Write(string name)
			{
				if (writes.Add(name) && Reads.Contains(name))
					throw new RebindImport();
			}
		}

		private static LambdaExpression ParseChunkCore(Lua runtime, LuaCompileOptions options, bool hasEnvironment, ILuaLexer code,
			Type typeDelegate, Type returnType, IEnumerable<KeyValuePair<string, Type>> args, ImportBindings imports)
		{
			var parameters = new List<ParameterExpression>();
			if (returnType is null)
				returnType = typeof(LuaResult);
			var globalScope = new GlobalScope(runtime, options, returnType, returnType == typeof(LuaResult) ? Expression.Property(null, Lua.ResultEmptyPropertyInfo) : null);

			// Registers the global LuaTable
			if (hasEnvironment)
			{
				var environment = Expression.Parameter(typeof(ILuaChunkEnvironment), "#environment");
				parameters.Add(environment);
				Expression Read(string name)
				{
					var property = Expression.Property(environment, name);
					return Expression.Condition(Expression.ReferenceEqual(environment, Expression.Constant(null, environment.Type)),
						Expression.Default(property.Type), property);
				}
				globalScope.ModuleParameter = Read(nameof(ILuaChunkEnvironment.Module));
				globalScope.AddExpression(Expression.Assign(globalScope.Environment = globalScope.RegisterVariable(typeof(object), csEnv),
					Read(nameof(ILuaChunkEnvironment.Environment))));
			}

			if (args != null)
			{
				foreach (var c in args)
				{
					if (c.Key == "..." && c.Value.IsArray)
						ParseLamdaDefinitionArgList(globalScope, parameters);
					else
						parameters.Add(globalScope.RegisterParameter(c.Value, c.Key)); // Register all arguments.
				}
			}

			// Get the first token
			if (code.Current is null)
				code.Next();

			if (returnType.IsByRefLike)
				throw ParseError(code.Current, "Cannot return a scoped view from a Lua function.");

			// Get the name for the chunk and clean it from all unwanted chars
			var source = new LuaSource(code.Current.Start.FileName);
			var chunkName = CreateNameFromFile(code.Current.Start.FileName);
			if ((globalScope.EmitDebug & LuaDebugLevel.RegisterMethods) == LuaDebugLevel.RegisterMethods)
				chunkName = Lua.RegisterUniqueName(chunkName);

			globalScope.Imports = imports;

			// Create the block
			ParseBlock(globalScope, code);

			if (code.Current.Typ != LuaToken.Eof)
				throw ParseError(code.Current, Properties.Resources.rsParseEof);

			// Create the function
			Expression body = source.Track(globalScope.CallFrame, globalScope.ExpressionBlock);
			if (!hasEnvironment && returnType == typeof(object))
				body = Expression.Call(typeof(LuaInteger), nameof(LuaInteger.ToClr), null, body);
			var chunk = typeDelegate is null ?
				Expression.Lambda(body, chunkName, parameters) :
				Expression.Lambda(typeDelegate, body, chunkName, parameters);
			if (globalScope.Rebindings != null)
				chunk = (LambdaExpression)new MergeRebindings(globalScope).Visit(chunk);
			// Infer proven value reads while the original member operations are
			// visible. Address-taken locals always need their own storage.
			chunk = globalScope.Inference?.Optimize(chunk, globalScope.References) ?? chunk;
			if (globalScope.HasViewReceivers)
				chunk = (LambdaExpression)new ViewBindings(globalScope.Iterators).Visit(chunk);
			chunk = (LambdaExpression)new BorrowLowering(globalScope, chunk).Visit(chunk);
			chunk = (LambdaExpression)(globalScope.References?.Visit(chunk) ?? chunk);
			return globalScope.HasViewAccess ? (LambdaExpression)new ViewCompiler().Visit(chunk) : chunk;
		} // func ParseChunk

		// A later capture needs a separate binding, so the prior borrow
		// cannot reach the closure. Once the whole function is available,
		// coalesce unobserved splits before checking for typed local reads.
		private sealed class MergeRebindings : DynamicExpressionVisitor
		{
			private readonly Dictionary<ParameterExpression, ParameterExpression> merged = new();
			private readonly HashSet<Expression> transfers = new();
			private readonly GlobalScope root;

			internal MergeRebindings(GlobalScope root)
			{
				this.root = root;
				foreach (var (prior, next, move, clear) in root.Rebindings)
				{
					if (root.Captures.Contains(next) || root.References?.Addressed.Contains(next) == true
						|| root.References?.Addressed.Contains(prior) == true)
						continue;
					var local = merged.GetValueOrDefault(prior, prior);
					merged.Add(next, local);
					if (root.Rebound.Remove(next))
						root.Rebound.Add(local);
					transfers.Add(move);
					transfers.Add(clear);
				}
			}

			protected override Expression VisitBlock(BlockExpression node)
				=> node.Update(node.Variables.Where(v => !merged.ContainsKey(v)), Visit(node.Expressions));

			protected override Expression VisitParameter(ParameterExpression node)
				=> merged.GetValueOrDefault(node, node);

			protected override Expression VisitBinary(BinaryExpression node)
			{
				if (transfers.Contains(node))
					return Expression.Default(node.Type);
				var copy = (BinaryExpression)base.VisitBinary(node);
				if (copy != node && root.ConversionInput(node) is Expression input)
					root.RecordConversion(copy, Visit(input));
				return copy;
			}
		}

		private static string CreateNameFromFile(string fileName)
		{
			var name = new StringBuilder(Path.GetFileNameWithoutExtension(fileName));
			var length = name.Length;
			for (var i = 0; i < length; i++)
			{
				switch (name[i])
				{
					case '.':
					case ';':
					case ',':
					case '+':
					case ':':
						name[i] = '_';
						break;
				}
			}
			return name.ToString();
		} // func CreateNameFromFile

		private static void ParseBlock(Scope scope, ILuaLexer code)
		{
			// Parse the statements in the block.
			var lastDebugInfo = -1;
			var inLoop = true;
			while (inLoop)
			{
				var debugInfoEmitted = false;

				if ((scope.EmitDebug & LuaDebugLevel.Line) != 0) // debug info for line
				{
					if (code.Current.Start.Line != lastDebugInfo)
					{
						lastDebugInfo = code.Current.Start.Line;
						scope.AddExpression(GetDebugInfo(code.Current, code.Current));
						debugInfoEmitted = true;
					}
				}

				switch (code.Current.Typ)
				{
					case LuaToken.Eof: // End of file
						inLoop = false;
						break;

					case LuaToken.KwReturn: //  The return-statement is only allowed on the end of a scope
						ParseReturn(scope, code);
						break;

					case LuaToken.Semicolon: // End of statement => ignore
						code.Next();
						break;

					default:
						if (!debugInfoEmitted && (scope.EmitDebug & LuaDebugLevel.Expression) != 0) // Start every statement with a debug point
							scope.AddExpression(GetDebugInfo(code.Current, code.Current));

						if (scope.ActivateRethrow && code.Current.Typ == LuaToken.Identifier && code.Current.Value == "rethrow")
						{
							code.Next();
							scope.AddExpression(Expression.Rethrow());
						}
						else if (!ParseStatement(scope, code)) // Parse normal statements
							inLoop = false;
						break;
				}
			}
			if (code.Current.Typ != LuaToken.KwUntil) // repeat also includes its condition in the body scope
				scope.FinishLabels();
			if (scope.EmitDebug != LuaDebugLevel.None)
				scope.AddExpression(Expression.ClearDebugInfo(code.Current.Start.Document)); // Clear debug info
		} // func ParseBlock

		private static void ParseReturn(Scope scope, ILuaLexer code)
		{
			// eat return
			code.Next();

			// Build the return expression for all parameters
			Expression exprReturnValue;

			if (IsExpressionStart(code)) // there is a return value
			{
				if (scope.ReturnsCallbackObject)
				{
					var start = code.Current;
					var values = ParseExpressionList(scope, code, InvokeResult.None).ToArray();
					if (values[0].Type == typeof(void))
						values[0] = Lua.EnsureType(values[0], typeof(LuaResult), forResult: true);
					// A CLR object[] is one value. Only a Lua result or varargs can expand.
					var result = values.Length == 1 ? values[0] : GetLuaResultExpression(scope, start, values);
					exprReturnValue = Expression.Call(typeof(LuaResult), nameof(LuaResult.ToCallbackObject), null,
						Lua.EnsureType(result, typeof(object)));
				}
				else if (scope.ReturnType == typeof(LuaResult))
				{
					exprReturnValue = GetLuaResultExpression(scope, code.Current, ParseExpressionList(scope, code).ToArray());
				}
				else if (scope.ReturnType.IsArray)
				{
					var typeArray = scope.ReturnType.GetElementType();
					exprReturnValue = Expression.NewArrayInit(
						typeArray,
						from c in ParseExpressionList(scope, code) select ConvertExpression(scope, code.Current, c, typeArray));
				}
				else
				{
					var exprList = new List<Expression>(ParseExpressionList(scope, code));

					var first = scope.StructReturnType is Type declared
						? CheckStructType(scope, code.Current, exprList[0], declared)
						: ConvertExpression(scope, code.Current, exprList[0], scope.ReturnType);
					if (exprList.Count == 1)
						exprReturnValue = first;
					else
					{
						var tmpVar = Expression.Variable(scope.ReturnType);
						exprList[0] = Expression.Assign(tmpVar, first);
						exprList.Add(tmpVar);
						exprReturnValue = Expression.Block(scope.ReturnType, new ParameterExpression[] { tmpVar }, exprList);
					}
				}
			}
			else // use the default-value
			{
				if (scope.ReturnsCallbackObject)
					exprReturnValue = Expression.Convert(Expression.Property(null, Lua.ResultEmptyPropertyInfo), typeof(object));
				else if (scope.ReturnType == typeof(LuaResult))
					exprReturnValue = Expression.Property(null, Lua.ResultEmptyPropertyInfo);
				else if (scope.ReturnType.IsArray)
					exprReturnValue = Expression.NewArrayInit(scope.ReturnType.GetElementType());
				else if (scope.StructReturnType is Type declared)
					exprReturnValue = Lua.EnsureType(Expression.Default(declared), typeof(object));
				else
					exprReturnValue = Expression.Default(scope.ReturnType);
			}

			if (code.Current.Typ == LuaToken.Semicolon)
				code.Next();

			scope.AddExpression(Expression.Goto(scope.LookupLabel(scope.ReturnType, csReturnLabel), exprReturnValue));
		} // func ParseReturn

		private static Expression GetLuaResultExpression(Scope scope, Token tStart, Expression[] exprs)
		{
			Expression exprReturnValue;
			if (exprs.Length == 1)
			{
				if (exprs[0].Type == typeof(LuaResult))
					exprReturnValue = exprs[0];
				else if (exprs[0].Type == typeof(LuaVarArg))
					exprReturnValue = Expression.New(Lua.ResultConstructorInfoArgN, Expression.Property(exprs[0], Lua.VarArgValuesPropertyInfo));
				else
					exprReturnValue = Expression.Call(Lua.ResultFromValueMethodInfo, ConvertExpression(scope.Runtime, tStart, exprs[0], typeof(object)));
			}
			else
			{
				exprReturnValue = Expression.New(Lua.ResultConstructorInfoArgN,
					Expression.NewArrayInit(typeof(object),
						from c in exprs select Lua.EnsureType(c, typeof(object))
					)
				);
			}
			return exprReturnValue;
		} // func GetLuaResultExpression

		private static bool IsExpressionStart(ILuaLexer code)
		{
			return code.Current.Typ == LuaToken.BracketOpen ||
				code.Current.Typ == LuaToken.Identifier ||
				code.Current.Typ == LuaToken.DotDotDot ||
				code.Current.Typ == LuaToken.String ||
				code.Current.Typ == LuaToken.Number ||
				code.Current.Typ == LuaToken.KwTrue ||
				code.Current.Typ == LuaToken.KwFalse ||
				code.Current.Typ == LuaToken.KwNil ||
				code.Current.Typ == LuaToken.BracketCurlyOpen ||
				code.Current.Typ == LuaToken.Minus ||
				code.Current.Typ == LuaToken.Dilde ||
				code.Current.Typ == LuaToken.Cross ||
				code.Current.Typ == LuaToken.KwNot ||
				code.Current.Typ == LuaToken.KwFunction ||
				code.Current.Typ == LuaToken.KwCast;
		} // func IsExpressionStart

		#endregion

		#region -- Parse Statement ----------------------------------------------------

		private static bool ParseStatement(Scope scope, ILuaLexer code)
		{
			switch (code.Current.Typ)
			{
				case LuaToken.Identifier: // Expression
				case LuaToken.DotDotDot:
				case LuaToken.BracketOpen:
				case LuaToken.String:
				case LuaToken.Number:
				case LuaToken.KwFalse:
				case LuaToken.KwTrue:
				case LuaToken.KwNil:
				case LuaToken.BracketCurlyOpen:
				case LuaToken.Minus:
				case LuaToken.KwCast:
					ParseExpressionStatement(scope, code, false);
					return true;

				case LuaToken.ColonColon: // Start of a label
					ParseLabel(scope, code);
					return true;

				case LuaToken.KwBreak:
					ParseBreak(scope, code);
					return true;

				case LuaToken.KwGoto:
					ParseGoto(scope, code);
					return true;

				case LuaToken.KwDo:
					ParseDoBlock(scope, code);
					return true;

				case LuaToken.KwWhile:
					ParseWhileLoop(scope, code);
					return true;

				case LuaToken.KwRepeat:
					ParseRepeatLoop(scope, code);
					return true;

				case LuaToken.KwIf:
					ParseIfStatement(scope, code);
					return true;

				case LuaToken.KwFor:
					ParseForLoop(scope, code);
					return true;

				case LuaToken.KwFunction:
					ParseFunction(scope, code, false);
					return true;

				case LuaToken.KwLocal:
					code.Next();
					if (code.Current.Typ == LuaToken.KwFunction)
						ParseFunction(scope, code, true);
					else
						ParseExpressionStatement(scope, code, true);
					return true;

				case LuaToken.InvalidChar:
				case LuaToken.InvalidComment:
				case LuaToken.InvalidString:
				case LuaToken.InvalidStringOpening:
					throw ParseError(code);

				default:
					return false;
			}
		}  // func ParseStatement

		private static Expression CheckStructType(Scope scope, Token token, Expression input, Type declared)
		{
			var value = Expression.Variable(typeof(object));
			var converted = Lua.EnsureType(ConvertExpression(scope, token, value, declared), typeof(object));
			return Expression.Block(new[] { value },
				Expression.Assign(value, ConvertExpression(scope.Runtime, token, input, typeof(object))),
				Expression.Condition(Expression.TypeIs(value, declared), value, converted));
		}

		// Table values and explicit object conversions may export a view or
		// borrow. Ordinary Lua transport, CLR arguments and captures stay separate.
		private static Expression ExportObject(Scope scope, Token token, Expression input, BoxTarget destination = BoxTarget.Object)
		{
			if (input.Type.IsByRefLike)
			{
				scope.Root.HasViewReceivers = true;
				return new ViewRegion(input, requested: typeof(object), destination: destination);
			}
			if (input.Type.IsValueType && typeof(IBoxable).IsAssignableFrom(input.Type))
				return ExportValue(input, false, destination);
			var value = ConvertExpression(scope, token, input, typeof(object));
			var method = destination switch
			{
				BoxTarget.TableOperand => nameof(LuaStruct.TableOperand),
				BoxTarget.TableValue => nameof(LuaStruct.TableValue),
				_ => nameof(LuaStruct.Export)
			};
			return Expression.Call(typeof(LuaStruct), method, null, value);
		}

		private static Expression AssignLocal(Scope scope, Token token, ParameterExpression local, Expression input)
		{
			scope.Root.WriteLocal(local);
			if (scope.IsConstLocal(local))
				throw ParseError(token, $"Attempt to assign to const variable '{local.Name}'.");
			if (local.Type.IsByRefLike && scope.IsOuterLocal(local))
				throw ParseError(token, $"Cannot store a scoped view in the outer local '{local.Name}'.");
			var declared = scope.GetStructType(local);
			if (declared != null)
				scope.Root.Declared[local] = declared;
			if (local.Type == typeof(object) && BorrowLowering.MayCarryLocation(input))
			{
				scope.Root.PossibleBorrows.Add(local);
				if (scope.Root.BorrowLocals.Contains(local))
					scope.Root.Rebound.Add(local);
			}
			var assignment = Expression.Assign(local, declared != null
				? CheckStructType(scope, token, input, declared)
				: scope.Root.ObjectLocals.Contains(local) ? ExportObject(scope, token, input)
				: input.Type.IsByRefLike && scope.Root.BorrowLocals.Contains(local)
					? Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.RejectViewCopy), null,
						Expression.Block(input, Expression.Constant(input.Type, typeof(Type))),
						Expression.Constant(local.Name), Expression.Default(typeof(LuaBorrow)))
				: local.Type.IsByRefLike && local.Type != input.Type
					? Expression.Block(input, Lua.ThrowExpression(LuaBorrow.RebindError(local.Name, local.Type, input.Type), local.Type))
				: ConvertExpression(scope, token, input, local.Type));

			// A callback may be parsed before the first ref use. Remember the
			// original input when a typed assignment could coerce it.
			if (declared != null || (local.Type != typeof(object) && local.Type != input.Type))
				scope.RecordConversion(assignment, input);
			return assignment;
		}

		private static bool StableInitializer(Scope scope, Token declaration, Expression value, bool isConst)
		{
			if (value.Type == typeof(object) || !isConst && scope.Root.Imports?.DynamicLocals.Contains(declaration) != false)
				return false;
			// A pattern-only collection has no IEnumerable fallback. Preserve a fresh
			// typed source until the loop can select its cursor, even for an ordinary struct.
			if (value.Type.IsValueType)
				return LuaStruct.IsStruct(value.Type) && !typeof(IBoxable).IsAssignableFrom(value.Type)
					&& !typeof(IEnumerable).IsAssignableFrom(value.Type)
					&& TypedIteration.TryCreate(scope, value, 1) != null;
			while (value is BlockExpression block && block.Expressions.Count == 2 && block.Expressions[0] is DebugInfoExpression)
				value = block.Expressions[1];
			return value is MethodCallExpression call && scope.Options.IsGlobalMethod(call.Method);
		}

		private static void ParseExpressionStatement(Scope scope, ILuaLexer code, bool isLocal)
		{
			List<(ParameterExpression Local, bool IsConst, bool Infer)> registerLocals = null;
			ParameterExpression closeLocal = null;
			var prefixes = new List<PrefixMemberInfo>();

			// parse the assignee list (var0, var1, var2, ...)
			while (true)
			{
				if (isLocal) // parse local variables
				{
					var infer = code.LookAhead.Typ != LuaToken.Colon;
					ParseIdentifierAndType(scope, code, out var tVar, out var typeVar);

					var exprVar = scope.CreateLocal(typeVar, tVar.Value);
					if (!infer && typeVar == typeof(object))
						scope.Root.ObjectLocals.Add(exprVar);
					var isConst = false;
					if (code.Current.Typ == LuaToken.Lower)
					{
						code.Next();
						var attribute = FetchToken(LuaToken.Identifier, code);
						if (attribute.Value == "close")
						{
							if (closeLocal != null)
								throw ParseError(tVar, "Multiple to-be-closed variables in one declaration.");
							closeLocal = exprVar;
						}
						else if (attribute.Value != "const")
							throw ParseError(attribute, $"Unknown local attribute '{attribute.Value}'.");
						FetchToken(LuaToken.Greater, code);
						isConst = true; // Both <const> and <close> prevent rebinding.
					}
					(registerLocals ??= new()).Add((exprVar, isConst, infer));

					var prefixMemberInfo = new PrefixMemberInfo(tVar, exprVar, null, null, null);
					prefixes.Add(prefixMemberInfo);
				}
				else // parse a assignee
				{
					// parse as a prefix
					prefixes.Add(ParsePrefix(scope, code));
				}

				// is there another prefix
				if (code.Current.Typ == LuaToken.Comma)
					code.Next();
				else
					break;
			}

			Expression BindInitializer(int index, Expression value)
			{
				// A dynamically initialized local could already hold this view type.
				// Keep a statically resolved producer typed across the assignment.
				// A local or field may alias a caller's ref parameter. Passing
				// such a location to a by-value continuation would detach it.
				if (registerLocals == null && index < prefixes.Count && value.Type.IsByRefLike
					&& value is MethodCallExpression or MemberExpression { Member: PropertyInfo } or IndexExpression or NewExpression
					&& prefixes[index] is { Member: null, Indices: null, Instance: ParameterExpression target }
					&& scope.Root.BorrowLocals.Contains(target) && scope.GetStructType(target) == null)
				{
					scope.Root.HasViewAccess = true;
					return Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Object), null,
						new ViewRegion(new ViewProducer(value), operation: true));
				}
				if (registerLocals == null || index >= registerLocals.Count)
					return value;

				var (local, isConst, infer) = registerLocals[index];
				if (local.Type == typeof(object) && local != closeLocal && (infer || scope.GetStructType(local) != null)
					&& scope.Root.KnownBorrows.Contains(value))
					scope.Root.KnownBorrows.Add(local);
				// A view has no object representation. Give the binding its real
				// type before parsing any later reads, captures or assignments.
				if (infer && local != closeLocal && (value.Type.IsByRefLike
					|| StableInitializer(scope, prefixes[index].Position, value, isConst)))
				{
					var typed = Expression.Variable(value.Type, local.Name);
					registerLocals[index] = (typed, isConst, infer);
					prefixes[index].Instance = typed;
					return value;
				}

				if (!isConst)
					return value;
				if (local == closeLocal || local.Type != typeof(object) || scope.GetStructType(local) != null)
					return value;

				var alias = ResolveTypeReference(value);
				if (!ReferenceEquals(alias, LuaType.Clr) && !LuaMemberAccess.CanAccess(alias?.Type, LuaMemberAccess.All))
					return value;

				// Type annotations can be resolved now. A non-public alias still
				// needs the runtime lookup for reads in each module.
				scope.RegisterTypeAlias(local, alias);
				return alias.Type?.IsVisible == false ? value : Expression.Constant(alias, typeof(object));
			}

			// Optional assign
			if (code.Current.Typ == LuaToken.Assign)
			{
				code.Next();

				// parse all expressions
				using (var expr = ParseExpressionList(scope, code, targets: prefixes.Count).GetEnumerator())
				{
					expr.MoveNext();

					// Preserve the direct path for declarations and simple stores. A
					// computed RHS may rebind a local receiver or index before the store.
					var first = prefixes[0];
					var directStore = code.Current.Typ != LuaToken.Comma &&
						(first.Member == null && first.Indices == null
							|| first.Instance.Type.IsByRefLike || expr.Current.Type.IsByRefLike
							|| expr.Current is ConstantExpression or ParameterExpression
								&& first.Indices?.Any(key => key is not (ConstantExpression or ParameterExpression)) != true);
					if (prefixes.Count == 1 && (isLocal || directStore))
					{
						var input = BindInitializer(0, expr.Current ?? Expression.Constant(null, typeof(object)));
						if (isLocal && registerLocals[0].Infer && closeLocal == null && registerLocals[0].Local.Type == typeof(object) && LocalInference.IsCandidate(input))
							scope.RegisterCandidate(registerLocals[0].Local);
						scope.AddExpression(prefixes[0].GenerateSet(scope, input));
						if (!isLocal && first.Instance is ParameterExpression target && first.Member == null && first.Indices == null
							&& !input.Type.IsByRefLike && !input.Type.IsByRef)
							scope.RebindLocal(target, input);
					}
					else if (expr.Current is null) // No expression, assign null
					{
						for (var i = 0; i < prefixes.Count; i++)
							scope.AddExpression(prefixes[i].GenerateSet(scope, Expression.Constant(null, typeof(object))));
					}
					else // assign on an unknown number of expressions
					{
						#region -- unknown number --
						var assignTempVars = new List<ParameterExpression>();
						var assignExprs = new List<Expression>();
						int expressionVarOffset;

						if (!isLocal)
							CaptureTargets(scope, prefixes, assignTempVars, assignExprs);

						// collect the results of the expressions
						expressionVarOffset = assignTempVars.Count;
						do
						{
							var initializer = BindInitializer(assignTempVars.Count - expressionVarOffset, expr.Current);
							ParseExpressionStatementExchangeToTempVar(assignTempVars, assignExprs, initializer);
						} while (expr.MoveNext());

						// Only the final expression can supply more than one value. Finish
						// deconstruction before any store, including earlier destinations.
						var last = assignTempVars.Count - expressionVarOffset - 1;
						var tail = assignTempVars[^1];
						var remaining = prefixes.Count - last;
						if (remaining > 1 && !tail.Type.IsByRefLike && LuaDeconstruction.CanDeconstruct(tail.Type))
						{
							tail = ParseExpressionStatementExchangeToTempVar(assignTempVars, assignExprs,
								Expression.Call(typeof(LuaDeconstruction), nameof(LuaDeconstruction.ExpandAssignment), null,
									Lua.EnsureType(tail, typeof(object)), Expression.Constant(remaining),
									scope.Module ?? Expression.Constant(null, typeof(Assembly)), Expression.Constant(scope.Runtime.Extensions)));
						}

						// Lua 5.4.9 stores right to left. Declarations still initialize in order.
						var hasLocalStore = false;
						var hasObjectStore = false;
						for (var n = 0; n < prefixes.Count; n++)
						{
							var i = isLocal ? n : prefixes.Count - 1 - n;
							Expression value;
							if (i >= last && (tail.Type == typeof(LuaResult) || tail.Type == typeof(LuaVarArg)))
								value = GetResultExpression(scope.Runtime, code.Current, tail, i - last);
							else if (i <= last)
								value = assignTempVars[i + expressionVarOffset];
							else
								value = Expression.Default(typeof(object));
							var target = prefixes[i];
							if (target is { Instance: ParameterExpression local, Member: null, Indices: null })
							{
								hasLocalStore = true;
								hasObjectStore |= scope.Root.ObjectLocals.Contains(local);
							}
							else if (target.Instance != scope.Root.Environment && LuaEmit.IsDynamicType(target.Instance.Type) && MayExport(value))
								hasObjectStore = true;
							assignExprs.Add(target.GenerateSet(scope, value));
						}

						// Assignment evaluates all operands into temporaries before the
						// stores. A view can be live while evaluating later operands.
						var firstView = assignTempVars.FindIndex(static temp => temp.Type.IsByRefLike);
						if (firstView >= 0)
							GuardViewSuffix(assignExprs, firstView + 1);
						if (hasLocalStore)
							(scope.Root.AssignmentTemps ??= new()).UnionWith(assignTempVars);
						Expression assignment = Expression.Block(assignTempVars, assignExprs);
						// A temporary may be the only storage for a dynamic view.
						// Keep it typed through the stores, even when no destination
						// local itself needs a borrow slot.
						if (hasLocalStore && hasObjectStore)
						{
							scope.Root.HasViewAccess = true;
							assignment = new ViewRegion(assignment, operation: true);
						}
						scope.AddExpression(assignment);

						#endregion
					}

					// A single declaration is still invisible to surplus initializers.
					while (expr.MoveNext())
						scope.AddExpression(registerLocals?[0].Local.Type.IsByRefLike == true ? GuardViewScope(expr.Current) : expr.Current);
				}
			}
			else if (isLocal)
			{
				foreach (var prefix in prefixes)
				{
					if (prefix.Instance.Type.IsByRefLike)
						throw ParseError(prefix.Position, "A scoped view needs a typed initializer.");
					scope.AddExpression(prefix.GenerateSet(scope, Expression.Constant(null, typeof(object))));
				}
			}
			else
			{
				for (var i = 0; i < prefixes.Count; i++)
				{
					if (prefixes[i].Arguments is null && !prefixes[i].MethodMember) // do not execute getMember
						throw ParseError(prefixes[i].Position, Properties.Resources.rsParseAssignmentExpected);

					scope.AddExpression(prefixes[i].GenerateGet(scope, InvokeResult.None));
				}
			}

			// register the variables
			if (registerLocals != null)
			{
				for (var i = 0; i < registerLocals.Count; i++)
				{
					var (local, isConst, infer) = registerLocals[i];
					scope.RegisterVariable(local);
					if (infer && !isConst && !local.Type.IsByRefLike && local.Type != typeof(object))
						(scope.Root.ImportedLocals ??= new()).Add(local, prefixes[i].Position);
					if (local.Type == typeof(object) && local != closeLocal && (infer || scope.GetStructType(local) != null))
						scope.Root.BorrowLocals.Add(local);
					if (isConst)
						scope.MarkConst(local);
				}
				if (closeLocal != null)
					scope.RegisterClose(closeLocal);
			}
		} // proc ParseExpressionStatement

		private static void CaptureTargets(Scope scope, List<PrefixMemberInfo> targets,
			List<ParameterExpression> temps, List<Expression> expressions)
		{
			// Like lparser.c's check_conflict, leave direct locals in their
			// registers until a later destination overwrites one. Computed keys
			// and receivers have already been evaluated at their position.
			const int maxShortStringBytes = 40;
			Expression Capture(Expression value, string field = null)
				=> value is ConstantExpression || value is ParameterExpression local
					&& !local.Type.IsByRefLike && (!scope.IsUpvalue(local) || field != null && LuaString.Length(field) <= maxShortStringBytes)
					? value : ParseExpressionStatementExchangeToTempVar(temps, expressions, value);

			for (var i = 0; i < targets.Count; i++)
			{
				var target = targets[i];
				if (target.Member != null || target.Indices != null)
				{
					// Lua 5.4.9 can write an upvalue directly only for a
					// short literal string (VINDEXUP), in either dot or bracket form.
					var key = target.Member ?? (target.Indices?.Length == 1
						&& target.Indices[0] is ConstantExpression { Value: string literal } ? literal : null);
					// luaK_indexed materializes an upvalue after evaluating
					// the key. A computed receiver runs before the key instead.
					var afterKey = target.Indices?.Length == 1 && target.Instance is ParameterExpression local
						&& !local.Type.IsByRefLike && scope.IsUpvalue(local);
					if (!afterKey)
						target.Instance = Capture(target.Instance, key);
					if (target.Indices != null)
						for (var j = 0; j < target.Indices.Length; j++)
							target.Indices[j] = Capture(target.Indices[j]);
					if (afterKey)
						target.Instance = Capture(target.Instance, key);
				}
				else if (target.Instance is ParameterExpression variable)
				{
					ParameterExpression saved = null;
					for (var k = 0; k < i; k++)
					{
						var earlier = targets[k];
						if (earlier.Member == null && earlier.Indices == null)
							continue;
						if (earlier.Instance == variable)
							earlier.Instance = saved ??= ParseExpressionStatementExchangeToTempVar(temps, expressions, variable);
						if (earlier.Indices != null)
							for (var j = 0; j < earlier.Indices.Length; j++)
								if (earlier.Indices[j] == variable)
									earlier.Indices[j] = saved ??= ParseExpressionStatementExchangeToTempVar(temps, expressions, variable);
					}
				}
			}
		}

		private static ParameterExpression ParseExpressionStatementExchangeToTempVar(List<ParameterExpression> assignTempVars, List<Expression> assignExprs, Expression expr)
		{
			var tmpVar = Expression.Variable(expr.Type);
			assignTempVars.Add(tmpVar);
			assignExprs.Add(Expression.Assign(tmpVar, expr));
			return tmpVar;
		} // func ParseExpressionStatementExchangeToTempVar

		private static void ParseIfStatement(Scope scope, ILuaLexer code)
		{
			// if expr then block { elseif expr then block } [ else block ] end
			FetchToken(LuaToken.KwIf, code);
			var expr = ConvertExpression(scope.Runtime, code.Current, ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug), typeof(bool));
			FetchToken(LuaToken.KwThen, code);

			scope.AddExpression(Expression.IfThenElse(expr, ParseIfElseBlock(scope, code), ParseElseStatement(scope, code)));
		} // proc ParseIfStatement

		private static Expression ParseElseStatement(Scope scope, ILuaLexer code)
		{
			if (code.Current.Typ == LuaToken.KwElseif)
			{
				code.Next();
				var expr = ConvertExpression(scope.Runtime, code.Current, ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug), typeof(bool));
				FetchToken(LuaToken.KwThen, code);

				return Expression.IfThenElse(expr, ParseIfElseBlock(scope, code), ParseElseStatement(scope, code));
			}
			else if (code.Current.Typ == LuaToken.KwElse)
			{
				code.Next();
				var block = ParseIfElseBlock(scope, code);
				FetchToken(LuaToken.KwEnd, code);
				return block;
			}
			else if (code.Current.Typ == LuaToken.KwEnd)
			{
				code.Next();
				return Expression.Empty();
			}
			else
				throw ParseError(code.Current, Properties.Resources.rsParseUnexpectedTokenElse);
		} // func ParseElseStatement

		private static Expression ParseIfElseBlock(Scope parent, ILuaLexer code)
		{
			var scope = new Scope(parent);
			ParseBlock(scope, code);
			return scope.ExpressionBlock;
		} // func ParseIfElseBlock

		#endregion

		#region -- Parse Prefix, Suffix -----------------------------------------------

		private static PrefixMemberInfo ParsePrefix(Scope scope, ILuaLexer code)
		{
			// prefix ::= Identifier suffix_opt |  '(' exp ')' suffix | literal | tablector

			var tStart = code.Current;
			PrefixMemberInfo info;
			switch (tStart.Typ)
			{
				case LuaToken.BracketOpen: // Parse a parenthesized expression.
					{
						code.Next();
						var singleVarArg = code.Current.Typ == LuaToken.DotDotDot && code.LookAhead.Typ == LuaToken.BracketClose;
						var expr = ConvertObjectExpression(scope.Runtime, tStart, ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug));
						FetchToken(LuaToken.BracketClose, code);
						// (...) selects one value (nil for an empty list) before any suffix or call.
						if (singleVarArg)
							expr = GetResultExpression(scope.Runtime, tStart, expr, 0);

						info = new PrefixMemberInfo(tStart, expr, null, null, null);
					}
					break;

				case LuaToken.DotDotDot:
				case LuaToken.Identifier:
					var t = code.Current;
					if (scope.Options.ClrEnabled && t.Value == csClr) // clr is a special package, that always exists if it's enabled (it's on by default)
					{
						code.Next();
						info = new PrefixMemberInfo(tStart, Expression.Property(null, Lua.TypeClrPropertyInfo), null, null, null);
					}
					else
					{
						string memberName;
						if (t.Typ == LuaToken.DotDotDot)
							memberName = csArgList;
						else if (t.Typ == LuaToken.KwCast)
							memberName = "cast";
						else
							memberName = t.Value;

						// try find member
						var p = scope.LookupExpression(memberName, t);
						if (p is null && memberName == "arg") // special case for arg vs ...
							p = scope.LookupExpression(csArgList, t);

						// argument list requested, but there is no one
						if (t.Typ == LuaToken.DotDotDot && p is null) 
							throw ParseError(t, Properties.Resources.rsParseNoArgList);

						code.Next();
						if (p is null) // No local variable found
							info = new PrefixMemberInfo(tStart, scope.LookupExpression(csEnv, t), t.Value, null, null);
						else
							info = new PrefixMemberInfo(tStart, p, null, null, null);
					}
					break;

				case LuaToken.KwCast:
					info = new PrefixMemberInfo(tStart, ParsePrefixCast(scope, code), null, null, null);
					break;

				case LuaToken.String: // Literal String
					info = new PrefixMemberInfo(tStart, Expression.Constant(FetchToken(LuaToken.String, code).Value, typeof(string)), null, null, null);
					break;

				case LuaToken.Number: // Numeric literal
					info = new PrefixMemberInfo(tStart, ParseNumber(scope.Runtime, FetchToken(LuaToken.Number, code)), null, null, null);
					break;

				case LuaToken.KwTrue: // Literal TRUE
					code.Next();
					info = new PrefixMemberInfo(tStart, Expression.Constant(true, typeof(bool)), null, null, null);
					break;

				case LuaToken.KwFalse: // Literal FALSE
					code.Next();
					info = new PrefixMemberInfo(tStart, Expression.Constant(false, typeof(bool)), null, null, null);
					break;

				case LuaToken.KwNil: // Literal NIL
					code.Next();
					info = new PrefixMemberInfo(tStart, Expression.Constant(null, typeof(object)), null, null, null);
					break;

				case LuaToken.BracketCurlyOpen: // tablector
					info = new PrefixMemberInfo(tStart, ParseTableConstructor(scope, code), null, null, null);
					break;

				case LuaToken.KwFunction: // Function definition
					code.Next();
					info = new PrefixMemberInfo(tStart, ParseLamdaDefinition(scope, code, "lambda", false, null), null, null, null);
					break;

				case LuaToken.InvalidChar:
				case LuaToken.InvalidComment:
				case LuaToken.InvalidString:
				case LuaToken.InvalidStringOpening:
					throw ParseError(code);

				default:
					throw ParseError(code.Current, Properties.Resources.rsParseUnexpectedTokenPrefix);
			}

			return ParseSuffix(scope, code, info);
		} // func ParsePrefix

		private static PrefixMemberInfo ParseSuffix(Scope scope, ILuaLexer code, PrefixMemberInfo info)
		{
			// suffix_opt ::= [ suffix ]
			// suffix ::= { '[' exp ']' | '.' Identifier | args | ':' Identifier args | ':' signature }
			// args ::= tablector | string | '(' explist ')'

			while (true)
			{
				switch (code.Current.Typ)
				{
					case LuaToken.BracketSquareOpen: // Index
						code.Next();
						var indices = code.Current.Typ == LuaToken.BracketSquareClose
							? Array.Empty<Expression>() : ParseExpressionList(scope, code).ToArray();
						FetchToken(LuaToken.BracketSquareClose, code);
						// Only a directly indexed CLR name may implicitly call a closed
						// method. Explicit calls and signature selectors need the group.
						var callable = code.Current.Typ is LuaToken.BracketOpen or LuaToken.BracketCurlyOpen or LuaToken.String
							|| code.Current.Typ == LuaToken.Colon && code.LookAhead.Typ == LuaToken.KwFunction;
						if (info.TryBindGeneric(scope, code, indices, callable))
							break;
						info.GenerateGet(scope, InvokeResult.Object, callable ? LuaMemberRead.IndexedCall : LuaMemberRead.Indexed);
						info.Indices = indices;
						break;

					case LuaToken.Dot: // Property of an class
						code.Next();
						info.GenerateGet(scope, InvokeResult.Object);
						info.SetMember(FetchToken(LuaToken.Identifier, code), false);
						break;

					case LuaToken.BracketOpen: // List of arguments
						info.SetCall(scope, ParseArgumentList(scope, code, info));
						break;

					case LuaToken.BracketCurlyOpen: // LuaTable as an argument
						info.SetCall(scope, new ArgumentsList(ParseTableConstructor(scope, code)));
						break;

					case LuaToken.String: // String as an argument
						info.SetCall(scope, new ArgumentsList(Expression.Constant(FetchToken(LuaToken.String, code).Value, typeof(object))));
						break;

					case LuaToken.Colon when code.LookAhead.Typ == LuaToken.KwFunction:
						var target = info.GenerateGet(scope, InvokeResult.Object, LuaMemberRead.Callable);
						info.Position = code.Current;
						code.Next(); // colon
						var signature = ParseMethodSignature(scope, code);
						var selected = LuaOverloadedMethod.SelectOverload(
							ConvertExpression(scope.Runtime, info.Position, target, typeof(object)), signature, scope.Module);
						info.Instance = MemberGetSandbox(scope, selected, target, null);
						break;

					case LuaToken.Colon: // Method call, or the end of an annotated argument.
						if (scope.ParsingArgument && code.LookAhead.Typ == LuaToken.Identifier
							&& !StartsColonCall(code))
							return info;
						code.Next();

						// Read the method name after the colon.
						info.GenerateGet(scope, InvokeResult.Object);
						info.SetMember(FetchToken(LuaToken.Identifier, code), true);
						if (FetchToken(LuaToken.BracketSquareOpen, code, true) != null)
						{
							var types = ParseExpressionList(scope, code).ToArray();
							FetchToken(LuaToken.BracketSquareClose, code);
							if (info.TryBindGeneric(scope, code, types, true))
								break;
							info.Indices = types;
							info.GenericSelf = Expression.Variable(info.Instance.Type, "#self");
						}

						// Parse the call arguments.
						switch (code.Current.Typ)
						{
							case LuaToken.BracketOpen: // Argument list
								info.Arguments = ParseArgumentList(scope, code, info, info.GenericSelf);
								break;

							case LuaToken.BracketCurlyOpen: // Table constructor argument
								info.Arguments = info.MethodArguments(ParseTableConstructor(scope, code));
								break;

							case LuaToken.String: // String literal argument
								info.Arguments = info.MethodArguments(Expression.Constant(FetchToken(LuaToken.String, code).Value, typeof(string)));
								break;
						}
						break;

					default:
						return info;
				}
			}
		} // func ParsePrefix

		// Inside an argument, x : T[U] can be a type annotation. A method
		// specialization requires arguments immediately after the final ']'.
		private static bool StartsColonCall(ILuaLexer code)
		{
			static bool StartsArguments(LuaToken token)
				=> token is LuaToken.BracketOpen or LuaToken.BracketCurlyOpen or LuaToken.String;

			if (code.LookAhead2.Typ != LuaToken.BracketSquareOpen || code is not LuaLexer lexer)
				return StartsArguments(code.LookAhead2.Typ);

			var depth = 0;
			foreach (var token in lexer.ReadAhead().Skip(1))
			{
				if (token.Typ == LuaToken.BracketSquareOpen)
					depth++;
				else if (depth == 0)
					return StartsArguments(token.Typ);
				else if (token.Typ == LuaToken.BracketSquareClose)
					depth--;
			}
			return false;
		}

		private static Type[] ParseMethodSignature(Scope scope, ILuaLexer code)
		{
			// signature ::= 'function' '(' [ ['ref'] type { ',' ['ref'] type } ] ')'
			FetchToken(LuaToken.KwFunction, code);
			FetchToken(LuaToken.BracketOpen, code);
			if (FetchToken(LuaToken.BracketClose, code, true) != null)
				return Type.EmptyTypes;

			var types = new List<Type>();
			do
			{
				var byRef = code.Current.Typ == LuaToken.Identifier && code.Current.Value == "ref" && code.LookAhead.Typ == LuaToken.Identifier;
				if (byRef)
					code.Next();
				var type = ParseType(scope, code, true).Type;
				types.Add(byRef ? type.MakeByRefType() : type);
			} while (FetchToken(LuaToken.Comma, code, true) != null);
			FetchToken(LuaToken.BracketClose, code);
			return types.ToArray();
		}

		private static ArgumentsList ParseArgumentList(Scope scope, ILuaLexer code, PrefixMemberInfo call, ParameterExpression self = null)
		{
			FetchToken(LuaToken.BracketOpen, code);

			// exprArgumentList := '(' [ exprArg { , exprArg } ] ')'
			var argumentsList = self == null ? new ArgumentsList() : new ArgumentsList(self);
			List<(int Index, Type Type)> annotations = null;
			while (code.Current.Typ != LuaToken.BracketClose)
			{
				Token tName = null;
				if (code.LookAhead.Typ == LuaToken.Assign) // named argument
				{
					tName = FetchToken(LuaToken.Identifier, code);
					code.Next(); // equal
				}

				// parse the expression
				var tFirst = code.Current;
				Expression expr;
				if (tFirst.Typ == LuaToken.KwFunction && annotations == null &&
					GetCallbackSignature(scope, call, argumentsList, tName, code) is CallbackSignature signature)
				{
					code.Next();
					expr = ParseLamdaDefinition(scope, code, "lambda", false, null, signature);
				}
				else if (tFirst.Typ == LuaToken.Identifier && tFirst.Value == "ref" && code.LookAhead.Typ == LuaToken.Identifier)
					expr = ParseReferenceArgument(scope, code);
				else
					expr = ParseExpression(scope, code, InvokeResult.LuaResult, scope.EmitExpressionDebug, argument: true);

				if (code.Current.Typ == LuaToken.Colon)
				{
					code.Next();
					var position = code.Current;
					var type = ParseType(scope, code, true).Type;
					if (type.IsByRefLike)
						throw ParseError(position, "Cannot use a scoped view as an argument annotation.");
					(annotations ??= new List<(int, Type)>()).Add((argumentsList.Count, type));
				}

				if (tName is null)
					argumentsList.AddPositionalArgument(tFirst, expr);
				else
					argumentsList.AddNamedArgument(tName, expr);

				// optinal comma
				FetchToken(LuaToken.Comma, code, true);
			}
			code.Next();
			argumentsList.ResolveArguments(scope, annotations);
			return argumentsList;
		} // func ParseArgumentList

		#endregion

		#region -- Parse Numer, HexNumber ---------------------------------------------

		private static Expression ParseNumber(Lua runtime, Token t)
		{
			var number = t.Value;
			if (String.IsNullOrEmpty(number))
				return Expression.Constant(0, Lua.GetIntegerType(runtime.NumberType));
			else
			{
				var v = Lua.RtParseLuaNumber(number, runtime.FloatType == LuaFloatType.Double);
				if (v != null)
					return Expression.Constant(runtime.IntegerType == LuaIntegerType.Int64 ? v : LuaInteger.ToClr(v));
				else
					throw ParseError(t, String.Format(Properties.Resources.rsParseConvertNumberError, number));
			}
		} // func ParseNumber

		#endregion

		#region -- Parse Expressions --------------------------------------------------

		private static IEnumerable<Expression> ParseExpressionList(Scope scope, ILuaLexer code, InvokeResult first = InvokeResult.LuaResult, int targets = 0)
		{
			while (true)
			{
				yield return ParseExpression(scope, code, --targets == 0 ? InvokeResult.SingleAssignment : first, scope.EmitExpressionDebug);
				first = InvokeResult.LuaResult;

				// A comma introduces the next expression.
				if (code.Current.Typ == LuaToken.Comma)
					code.Next();
				else
					break;
			}
		} // func ParseExpressionList

		private static Expression ParseExpression(Scope scope, ILuaLexer code, InvokeResult result, bool isDebug, bool argument = false)
		{
			var tStart = code.Current;
			var doWrap = false;
			var outerArgument = scope.ParsingArgument;
			scope.ParsingArgument = argument;
			var expr = ParseExpression(scope, code, result, ref doWrap);
			scope.ParsingArgument = outerArgument;
			if (doWrap && isDebug)
				return WrapDebugInfo(true, false, tStart, code.Current, expr);
			else
				return expr;
		} // func ParseExpression

		private static Expression ParseExpression(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// expr ::= exprOr
			return ParseExpressionOr(scope, code, result, ref doWrap);
		} // func ParseExpression

		private static Expression ParseExpressionOr(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprOr ::= exprAnd { or exprAnd }
			var expr = ParseExpressionAnd(scope, code, result, ref doWrap);

			while (code.Current.Typ == LuaToken.KwOr)
			{
				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, ExpressionType.OrElse, expr, ParseExpressionAnd(scope, code, InvokeResult.Object, ref doWrap));
				doWrap |= true;
			}

			return expr;
		} // func ParseExpressionOr

		private static Expression ParseExpressionAnd(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprAnd ::= exprCmp { and exprCmp }
			var expr = ParseExpressionCmp(scope, code, result, ref doWrap);

			while (code.Current.Typ == LuaToken.KwAnd)
			{
				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, ExpressionType.AndAlso, expr, ParseExpressionCmp(scope, code, InvokeResult.Object, ref doWrap));
				doWrap |= true;
			}

			return expr;
		} // func ParseExpressionAnd

		private static Expression ParseExpressionCmp(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprCmp ::= exprBitOr { ( < | > | <= | >= | ~= | == ) exprBitOr }
			var tStart = code.Current;
			var expr = ParseExpressionBitOr(scope, code, result, ref doWrap);

			while (true)
			{
				var tokenTyp = code.Current.Typ;
				ExpressionType exprTyp;
				if (tokenTyp == LuaToken.Lower)
					exprTyp = ExpressionType.LessThan;
				else if (tokenTyp == LuaToken.Greater)
					exprTyp = ExpressionType.GreaterThan;
				else if (tokenTyp == LuaToken.LowerEqual)
					exprTyp = ExpressionType.LessThanOrEqual;
				else if (tokenTyp == LuaToken.GreaterEqual)
					exprTyp = ExpressionType.GreaterThanOrEqual;
				else if (tokenTyp == LuaToken.NotEqual)
					exprTyp = ExpressionType.NotEqual;
				else if (tokenTyp == LuaToken.Equal)
					exprTyp = ExpressionType.Equal;
				else
					return expr;
				code.Next();

				expr = BinaryOperationExpression(scope, code.Current, exprTyp, expr, ParseExpressionBitOr(scope, code, InvokeResult.Object, ref doWrap));
				doWrap |= true;
			}
		} // func ParseExpressionCmp

		private static Expression ParseExpressionBitOr(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprBitOr ::= exprBitXOr { | exprBitXOr }
			var expr = ParseExpressionBitXOr(scope, code, result, ref doWrap);

			while (code.Current.Typ == LuaToken.BitOr)
			{
				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, ExpressionType.Or,
					expr,
					ParseExpressionBitXOr(scope, code, InvokeResult.Object, ref doWrap)
				);
				doWrap |= true;
			}

			return expr;
		} // func ParseExpressionBitOr

		private static Expression ParseExpressionBitXOr(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprBitXOr ::= exprBitAnd { ~ exprBitAnd }
			var expr = ParseExpressionBitAnd(scope, code, result, ref doWrap);

			while (code.Current.Typ == LuaToken.Dilde)
			{
				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, ExpressionType.ExclusiveOr,
					expr,
					ParseExpressionBitAnd(scope, code, InvokeResult.Object, ref doWrap)
				);
				doWrap |= true;
			}

			return expr;
		} // func ParseExpressionBitXOr

		private static Expression ParseExpressionBitAnd(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprBitAnd ::= exprShift { & exprShift }
			var expr = ParseExpressionShift(scope, code, result, ref doWrap);

			while (code.Current.Typ == LuaToken.BitAnd)
			{
				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, ExpressionType.And,
					expr,
					ParseExpressionShift(scope, code, InvokeResult.Object, ref doWrap)
				);
				doWrap |= true;
			}

			return expr;
		} // func ParseExpressionBitAnd

		private static Expression ParseExpressionShift(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprShift ::= exprCon { ( << | >> ) exprCon }
			var expr = ParseExpressionCon(scope, code, result, ref doWrap);

			while (true)
			{
				var tokenTyp = code.Current.Typ;
				ExpressionType exprTyp;

				if (tokenTyp == LuaToken.ShiftLeft)
					exprTyp = ExpressionType.LeftShift;
				else if (tokenTyp == LuaToken.ShiftRight)
					exprTyp = ExpressionType.RightShift;
				else
					return expr;

				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, exprTyp, expr, ParseExpressionCon(scope, code, InvokeResult.Object, ref doWrap));
				doWrap |= true;
			}
		} // func ParseExpressionShift

		private static Expression ParseExpressionCon(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// exprCon::= exprPlus { '..' exprPlus }
			var exprs = new List<Expression>
			{
				ParseExpressionPlus(scope, code, result, ref doWrap)
			};

			while (code.Current.Typ == LuaToken.DotDot)
			{
				code.Next();
				exprs.Add(ParseExpressionPlus(scope, code, InvokeResult.Object, ref doWrap));
			}

			// Build the concatenation expression.
			if (exprs.Count > 1)
			{
				doWrap |= true;
				return ConcatOperationExpression(scope.Runtime, code.Current, exprs.ToArray());
			}
			else
				return exprs[0];
		} // func ParseExpressionCon

		private static Expression ParseExpressionPlus(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// expPlus ::= expMul { ( + | - ) expMul}
			var expr = ParseExpressionMultiply(scope, code, result, ref doWrap);

			while (true)
			{
				var tokenTyp = code.Current.Typ;
				ExpressionType exprTyp;
				if (tokenTyp == LuaToken.Plus)
					exprTyp = ExpressionType.Add;
				else if (tokenTyp == LuaToken.Minus)
					exprTyp = ExpressionType.Subtract;
				else
					return expr;

				code.Next();
				expr = BinaryOperationExpression(scope, code.Current, exprTyp, expr, ParseExpressionMultiply(scope, code, InvokeResult.Object, ref doWrap));
				doWrap |= true;
			}
		} // func ParseExpressionPlus

		private static Expression ParseExpressionMultiply(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// expMul ::= expUn { ( * | / | // | % ) expUn }
			var expr = ParseExpressionUnary(scope, code, result, ref doWrap);

			while (true)
			{
				var tokenTyp = code.Current.Typ;
				ExpressionType exprTyp;
				if (tokenTyp == LuaToken.Star)
					exprTyp = ExpressionType.Multiply;
				else if (tokenTyp == LuaToken.Slash)
					exprTyp = ExpressionType.Divide;
				else if (tokenTyp == LuaToken.SlashShlash)
					exprTyp = Lua.IntegerDivide;
				else if (tokenTyp == LuaToken.Percent)
					exprTyp = ExpressionType.Modulo;
				else
					return expr;

				code.Next();

				expr = BinaryOperationExpression(scope, code.Current, exprTyp, expr, ParseExpressionUnary(scope, code, InvokeResult.Object, ref doWrap));
				doWrap |= true;
			}
		} // func ParseExpressionMultiply

		private static Expression ParseExpressionUnary(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// expUn ::= { 'not' | - | # | ~ } expPow
			var typ = code.Current.Typ;
			if (typ == LuaToken.KwNot ||
					typ == LuaToken.Minus ||
					typ == LuaToken.Dilde ||
					typ == LuaToken.Cross)
			{
				code.Next();
				var expr = ParseExpressionUnary(scope, code, InvokeResult.Object, ref doWrap);
				doWrap |= true;

				ExpressionType exprType;
				if (typ == LuaToken.KwNot)
					exprType = ExpressionType.Not;
				else if (typ == LuaToken.Minus)
					exprType = ExpressionType.Negate;
				else if (typ == LuaToken.Dilde)
					exprType = ExpressionType.OnesComplement;
				else
					exprType = ExpressionType.ArrayLength;

				doWrap |= true;
				return UnaryOperationExpression(scope, code.Current, exprType, expr);
			}
			else
				return ParseExpressionPower(scope, code, result, ref doWrap);
		} // func ParseExpressionUnary

		private static Expression ParseExpressionPower(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// expPow ::= cast [ ^ expUn ]
			var expr = ParseExpressionCast(scope, code, result, ref doWrap);

			if (code.Current.Typ == LuaToken.Caret)
			{
				code.Next();
				doWrap |= true;
				return BinaryOperationExpression(scope, code.Current, ExpressionType.Power, expr, ParseExpressionUnary(scope, code, InvokeResult.Object, ref doWrap));
			}
			else
				return expr;
		} // func ParseExpressionPower

		private static Expression ParseExpressionCast(Scope scope, ILuaLexer code, InvokeResult result, ref bool doWrap)
		{
			// cast ::= cast(type, expr)
			PrefixMemberInfo prefix;
			if (code.Current.Typ == LuaToken.KwCast)
			{
				var tStart = code.Current;
				doWrap |= true;
				prefix = new PrefixMemberInfo(tStart, ParsePrefixCast(scope, code), null, null, null);
				ParseSuffix(scope, code, prefix);
			}
			else
				prefix = ParsePrefix(scope, code);

			// A dynamically bound property call has no Invoke node for the usual
			// result adjustment. Tell its binder when expansion is impossible.
			var single = result == InvokeResult.SingleAssignment || code.Current.Typ == LuaToken.Comma;
			return prefix.GenerateGet(scope, result == InvokeResult.SingleAssignment ? InvokeResult.LuaResult : result,
				single ? LuaMemberRead.SingleValue : LuaMemberRead.Value);
		} // func ParseExpressionCast

		private static Expression ParsePrefixCast(Scope scope, ILuaLexer code)
		{
			LuaType luaType;
			var t = code.Current;
			code.Next();

			FetchToken(LuaToken.BracketOpen, code);

			// Read the type
			luaType = ParseType(scope, code, true);
			FetchToken(LuaToken.Comma, code);

			var doWrap = scope.EmitExpressionDebug;
			var expr = ParseExpression(scope, code, InvokeResult.Object, ref doWrap);

			FetchToken(LuaToken.BracketClose, code);

			return luaType.Type == typeof(object) ? ExportObject(scope, t, expr) : ConvertExpression(scope, t, expr, luaType);
		} // func ParsePrefixCast

		private static void ParseIdentifierAndType(Scope scope, ILuaLexer code, out Token tokenName, out Type type)
		{
			// var ::= name ':' type
			tokenName = FetchToken(LuaToken.Identifier, code);
			if (code.Current.Typ == LuaToken.Colon)
			{
				code.Next();
				type = ParseType(scope, code, true);
			}
			else
				type = typeof(object);
		} // func ParseIdentifierAndType

		private static LuaType ParseType(Scope scope, ILuaLexer code, bool needType)
		{
			// is the first token an alias
			var currentType = ParseFirstType(scope, code);

			while (code.Current.Typ == LuaToken.Dot ||
						code.Current.Typ == LuaToken.Plus ||
						code.Current.Typ == LuaToken.BracketSquareOpen)
			{
				if (code.Current.Typ == LuaToken.BracketSquareOpen)
				{
					var bracket = code.Current;
					var genericeTypes = new List<LuaType>();
					code.Next();
					if (code.Current.Typ != LuaToken.BracketSquareClose)
					{
						genericeTypes.Add(ParseType(scope, code, needType));
						while (code.Current.Typ == LuaToken.Comma)
						{
							code.Next();
							genericeTypes.Add(ParseType(scope, code, needType));
						}
					}
					FetchToken(LuaToken.BracketSquareClose, code);

					if (currentType.Type?.IsByRefLike == true || genericeTypes.Any(t => t.Type?.IsByRefLike == true))
						throw ParseError(bracket, "Cannot use a scoped view as an array element or generic argument.");

					if (genericeTypes.Count == 0) // create a array at the end
					{
						if (currentType.Type is null)
							throw ParseError(code.Current, String.Format(Properties.Resources.rsParseUnknownType, currentType.FullName));
						if (currentType.Type == typeof(void))
							throw ParseError(bracket, "Cannot use void as an array element.");

						currentType = LuaType.GetType(currentType.AddType("[]", false, 1));
					}
					else // build a generic type
					{
						try
						{
							currentType = currentType.MakeGenericLuaType(genericeTypes.ToArray(), true);
						}
						catch (ArgumentException e)
						{
							throw ParseError(code.Current, e.Message);
						}
					}
				}
				else
				{
					code.Next();
					currentType = LuaType.GetType(currentType.AddType(FetchToken(LuaToken.Identifier, code).Value, false, null));
				}
			}

			if (needType && currentType.Type is null)
				throw ParseError(code.Current, String.Format(Properties.Resources.rsParseUnknownType, currentType.FullName));

			return currentType;
		} // func ParseType

		private static Expression UnwrapTypeReference(Expression expr)
		{
			if (expr is UnaryExpression { NodeType: ExpressionType.Convert, Method: null } conversion && expr.Type == typeof(object))
				expr = conversion.Operand;
			return DebugArgument(expr) is Expression input ? UnwrapTypeReference(input) : expr;
		}

		// WrapDebugInfo stores the last argument, receiver or index in a temporary.
		private static Expression DebugArgument(Expression expr)
		{
			if (expr is BlockExpression block && block.Variables.Count == 1 && block.Expressions.Count == 3
				&& block.Expressions[0] is BinaryExpression { NodeType: ExpressionType.Assign } assign
				&& block.Expressions[1] is DebugInfoExpression && assign.Left == block.Variables[0] && block.Expressions[2] == assign.Left)
				return assign.Right;
			return null;
		}

		// Recognize only built-in clr lookups and earlier aliases. Never execute an initializer
		// to discover its type. Calls, sandbox wrappers and non-type values stay dynamic.
		private static LuaType ResolveTypeReference(Expression expr)
		{
			expr = UnwrapTypeReference(expr);
			if (expr is MemberExpression root && root.Member == Lua.TypeClrPropertyInfo)
				return LuaType.Clr;
			if (expr is ConstantExpression { Value: LuaType alias })
				return alias;
			if (expr is not DynamicExpression access)
				return null;
			var binder = access.Binder is LuaModuleBinder wrapped ? wrapped.Binder : access.Binder;
			var count = access.Arguments.Count - (access.Binder is LuaModuleBinder ? 1 : 0);
			if (binder is not (Lua.LuaGetMemberBinder or Lua.LuaGetIndexBinder))
				return null;

			var parent = ResolveTypeReference(access.Arguments[0]);
			if (parent is null)
				return null;
			if (binder is Lua.LuaGetMemberBinder member)
			{
				if (ReferenceEquals(parent, LuaType.Clr) && member.Name is "exception" or "traceback")
					return null;
				return LuaType.GetType(parent.AddType(member.Name, false, null));
			}

			if (ReferenceEquals(parent, LuaType.Clr))
				return count == 2 && UnwrapTypeReference(access.Arguments[1]) is ConstantExpression { Value: string name }
					? LuaType.GetBuiltinType(name)
					: null;

			// Leave unsupported view types to the checked runtime operation so
			// an untaken branch stays harmless and pcall can handle the error.
			if (parent.Type?.IsByRefLike == true)
				return null;
			if (count == 1)
			{
				try
				{
					return parent.MakeArrayLuaType(1, false);
				}
				catch (TypeLoadException) // Let Lua handle invalid element types at execution time.
				{
					return null;
				}
			}
			var args = new LuaType[count - 1];
			for (var i = 0; i < args.Length; i++)
			{
				args[i] = ResolveTypeReference(access.Arguments[i + 1]);
				if (args[i]?.Type?.IsVisible != true || args[i].Type.IsByRefLike)
					return null;
			}
			try
			{
				return parent.MakeGenericLuaType(args, false);
			}
			catch (ArgumentException) // A generic constraint can fail at runtime.
			{
				return null;
			}
		}

		private static LuaType ParseFirstType(Scope scope, ILuaLexer code)
		{
			var token = FetchToken(LuaToken.Identifier, code);
			var typeName = token.Value;
			if (scope.Options.ClrEnabled && typeName == csClr && code.Current.Typ == LuaToken.Dot)
				return LuaType.Clr;
			if (scope.LookupExpression(typeName, token) is ParameterExpression local && scope.GetTypeAlias(local) is LuaType alias)
				return alias;
			return LuaType.GetCachedType(typeName) ?? LuaType.GetType(LuaType.Clr.AddType(typeName, false, null));
		} // func ParseFirstType

		#endregion

		#region -- Parse Goto, Label --------------------------------------------------

		private static void ParseGoto(Scope scope, ILuaLexer code)
		{
			// goto Identifier
			FetchToken(LuaToken.KwGoto, code);

			scope.AddGoto(FetchToken(LuaToken.Identifier, code));
		} // proc ParseGoto

		private static void ParseLabel(Scope scope, ILuaLexer code)
		{
			// Consecutive labels and semicolons are empty statements. Trailing labels
			// lie outside the block's locals, except before a repeat loop's condition.
			var names = new List<Token>();
			do
			{
				FetchToken(LuaToken.ColonColon, code);
				names.Add(FetchToken(LuaToken.Identifier, code));
				FetchToken(LuaToken.ColonColon, code);
				while (code.Current.Typ == LuaToken.Semicolon)
					code.Next();
			} while (code.Current.Typ == LuaToken.ColonColon);

			var atEnd = code.Current.Typ is LuaToken.KwEnd or LuaToken.KwElse or LuaToken.KwElseif or LuaToken.Eof;
			foreach (var name in names)
				scope.AddLabel(name, atEnd);
		} // proc ParseLabel

		#endregion

		#region -- Parse Loops --------------------------------------------------------

		private static void ParseDoBlock(Scope scope, ILuaLexer code)
		{
			FetchToken(LuaToken.KwDo, code);
			var body = new Scope(scope);
			ParseBlock(body, code);
			FetchToken(LuaToken.KwEnd, code);

			// check for catch blocks
			var exprFinallyBlock = (Expression)null;
			var exprCatch = new List<CatchBlock>();
			var legacyCatch = Expression.Variable(typeof(LuaThread.LegacyCatch));
			if (code.Current.Typ == LuaToken.BracketOpen)
			{
				code.Next();

				while (code.Current.Typ != LuaToken.BracketClose)
				{
					FetchToken(LuaToken.KwFunction, code);
					if (code.Current.Typ == LuaToken.BracketOpen)
					{
						code.Next();

						var exceptionName = FetchToken(LuaToken.Identifier, code);
						Type exceptionType;

						if (code.Current.Typ == LuaToken.Colon)
						{
							code.Next();

							// check if the type is inherited from Exception
							exceptionType = ParseType(scope, code, true).Type;
							if (!typeof(Exception).GetTypeInfo().IsAssignableFrom(exceptionType.GetTypeInfo()))
								throw ParseError(code.Current, String.Format(Properties.Resources.rsParseCatchVarTypeMustAssignableToException, exceptionType.FullName));
						}
						else
							exceptionType = typeof(Exception);

						FetchToken(LuaToken.BracketClose, code);

						var exceptionScope = new CatchScope(scope, Expression.Parameter(exceptionType, exceptionName.Value));
						ParseBlock(exceptionScope, code);

						var filter = Expression.Call(legacyCatch, nameof(LuaThread.LegacyCatch.Accept), null, exceptionScope.ExceptionVariable);
						exprCatch.Add(Expression.MakeCatchBlock(exceptionType, exceptionScope.ExceptionVariable, exceptionScope.ExpressionBlock, filter));
					}
					else
					{
						var finallyScope = new Scope(scope);
						ParseBlock(finallyScope, code);

						exprFinallyBlock = finallyScope.ExpressionBlock;
					}

					FetchToken(LuaToken.KwEnd, code);
					FetchToken(LuaToken.Comma, code, true);
				}

				FetchToken(LuaToken.BracketClose, code);
			}

			if (exprCatch.Count > 0)
			{
				var exit = Expression.Call(legacyCatch, nameof(LuaThread.LegacyCatch.Exit), null);
				var block = Expression.TryFinally(body.ExpressionBlock, exit);
				scope.AddExpression(Expression.Block(new[] { legacyCatch },
					Expression.MakeTry(typeof(void), block, exprFinallyBlock, null, exprCatch)));
			}
			else
				scope.AddExpression(exprFinallyBlock == null ? body.ExpressionBlock : Expression.TryFinally(body.ExpressionBlock, exprFinallyBlock));
		} // ParseDoBlock

		private static void ParseWhileLoop(Scope scope, ILuaLexer code)
		{
			var loopScope = new LoopScope(scope);
			FetchToken(LuaToken.KwWhile, code);
			var condition = ConvertExpression(scope.Runtime, code.Current,
				ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug), typeof(bool));

			FetchToken(LuaToken.KwDo, code);
			ParseBlock(loopScope, code);
			FetchToken(LuaToken.KwEnd, code);

			// Re-enter the body block on each iteration so captured locals get fresh storage.
			scope.AddExpression(Expression.Block(
				Expression.Label(loopScope.ContinueLabel),
				Expression.IfThenElse(condition, loopScope.ExpressionBlock, Expression.Goto(loopScope.BreakLabel)),
				Expression.Goto(loopScope.ContinueLabel),
				Expression.Label(loopScope.BreakLabel)
			));
		} // func ParseWhileLoop

		private static void ParseRepeatLoop(Scope scope, ILuaLexer code)
		{
			var loopScope = new LoopScope(scope);
			FetchToken(LuaToken.KwRepeat, code);
			ParseBlock(loopScope, code);

			// The condition can still see this iteration's locals.
			FetchToken(LuaToken.KwUntil, code);
			var condition = ConvertExpression(scope.Runtime, code.Current,
				ParseExpression(loopScope, code, InvokeResult.Object, loopScope.EmitExpressionDebug), typeof(bool));
			loopScope.AddExpression(Expression.IfThenElse(condition,
				Expression.Empty(), Expression.Goto(loopScope.ContinueLabel)));
			loopScope.FinishLabels();

			scope.AddExpression(Expression.Block(
				Expression.Label(loopScope.ContinueLabel),
				loopScope.ExpressionBlock,
				Expression.Label(loopScope.BreakLabel)
			));
		} // func ParseRepeatLoop

		private static void ParseForLoop(Scope scope, ILuaLexer code)
		{
			// for name
			FetchToken(LuaToken.KwFor, code);
			var inferLoopVar = code.LookAhead.Typ != LuaToken.Colon;
			ParseIdentifierAndType(scope, code, out var tLoopVar, out var typeLoopVar);
			if (code.Current.Typ == LuaToken.Assign)
			{
				// = exp, exp [, exp] do block end
				FetchToken(LuaToken.Assign, code);
				var loopStart = ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug);
				FetchToken(LuaToken.Comma, code);
				var loopEnd = ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug);
				if (typeLoopVar.IsByRefLike || loopStart.Type.IsByRefLike || loopEnd.Type.IsByRefLike)
					throw ParseError(tLoopVar, "Cannot use a scoped view as a numeric loop variable or bound.");
				Expression loopStep;
				if (code.Current.Typ == LuaToken.Comma)
				{
					code.Next();
					loopStep = ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug);
					if (loopStep.Type.IsByRefLike)
						throw ParseError(tLoopVar, "Cannot use a scoped view as a numeric loop step.");
				}
				else if (loopStart.Type == typeof(LuaInteger))
					loopStep = Expression.Constant(new LuaInteger(1));
				else if (loopStart.Type == typeof(int))
					loopStep = Expression.Constant(1);
				else if (loopStart.Type == typeof(long))
					loopStep = Expression.Constant(1L);
				else if (loopStart.Type == typeof(float))
					loopStep = Expression.Constant(1.0f);
				else if (loopStart.Type == typeof(double))
					loopStep = Expression.Constant(1.0);
				else
					loopStep = Expression.Constant(Lua.RtConvertValue(1, loopStart.Type));

				var loopScope = new LoopScope(scope);
				var counterType = typeLoopVar == typeof(object)
					? LuaEmit.LiftType(LuaEmit.LiftType(loopStart.Type, loopEnd.Type), loopStep.Type) : typeLoopVar;
				var loopVarParameter = loopScope.RegisterVariable(inferLoopVar ? counterType : typeLoopVar, tLoopVar.Value);
				if (!inferLoopVar && typeLoopVar == typeof(object))
					scope.Root.ObjectLocals.Add(loopVarParameter);

				FetchToken(LuaToken.KwDo, code);
				ParseBlock(loopScope, code);
				FetchToken(LuaToken.KwEnd, code);
				scope.AddExpression(GenerateForLoop(loopScope, tLoopVar, loopVarParameter, counterType, loopStart, loopEnd, loopStep));
			}
			else
			{
				// {, name} in explist do block end

				// The iterator state outlives each individual loop body.
				var iteratorScope = new Scope(scope);
				var loopScope = new LoopScope(iteratorScope);
				var names = new List<(Token Name, Type Type, bool Infer)> { (tLoopVar, typeLoopVar, inferLoopVar) };
				while (code.Current.Typ == LuaToken.Comma)
				{
					code.Next();
					var infer = code.LookAhead.Typ != LuaToken.Colon;
					ParseIdentifierAndType(scope, code, out tLoopVar, out typeLoopVar);
					names.Add((tLoopVar, typeLoopVar, infer));
				}

				// Keep CLR arrays intact. StartForLoop expands actual Lua result lists.
				FetchToken(LuaToken.KwIn, code);
				var explist = ParseExpressionList(scope, code, InvokeResult.None).ToArray();

				// Resolve every scoped view before parsing its uses, including captures.
				var source = explist.Length == 1 ? explist[0] : null;
				if (source is ParameterExpression localSource && scope.GetStructType(localSource) is Type declaredSource)
					source = Expression.Unbox(localSource, declaredSource);
				var iteration = source == null ? null : TypedIteration.TryCreate(scope, source, names.Count);
				if (iteration != null && names.Count > 1)
					iteration.BindDeconstruction(scope, names[0].Name, names.Count);
				var loopVars = new List<ParameterExpression>(names.Count);
				foreach (var (name, declared, infer) in names)
				{
					var valueType = iteration?.ValueType(loopVars.Count);
					var type = infer && valueType?.IsByRefLike == true ? valueType : declared;
					var local = loopScope.RegisterVariable(loopScope.CreateLocal(type, name.Value));
					if (!infer && type == typeof(object))
						scope.Root.ObjectLocals.Add(local);
					loopVars.Add(local);
				}

				FetchToken(LuaToken.KwDo, code);
				ParseBlock(loopScope, code);
				FetchToken(LuaToken.KwEnd, code);

				scope.AddExpression(iteration?.Generate(iteratorScope, loopScope, loopVars, names)
					?? GenerateForLoop(iteratorScope, loopScope, tLoopVar, loopVars, explist));
			}
		} // func ParseForLoop

		private static Expression GenerateForLoop(LoopScope loopScope, Token tStart, ParameterExpression loopVar, Type counterType, Expression loopStart, Expression loopEnd, Expression loopStep)
		{
			const string csVar = "#var";
			const string csEnd = "#end";
			const string csStep = "#step";
			var internLoopVar = Expression.Variable(counterType, csVar);
			var endVar = Expression.Variable(loopEnd.Type, csEnd);
			var stepVar = Expression.Variable(loopStep.Type, csStep);
			var labelLoop = Expression.Label("#loop");

			// Replacing an explicitly object-typed local never changes the
			// numeric type or the current value of the private counter.
			loopScope.InsertExpression(0, loopScope.Root.ObjectLocals.Contains(loopVar)
				? AssignLocal(loopScope, tStart, loopVar, internLoopVar)
				: Expression.Assign(loopVar, internLoopVar));

			// Build the loop block.
			return Expression.Block(new ParameterExpression[] { internLoopVar, endVar, stepVar },
				Expression.Assign(internLoopVar, ConvertExpression(loopScope.Runtime, tStart, loopStart, internLoopVar.Type)),
				Expression.Assign(endVar, loopEnd),
				Expression.Assign(stepVar, loopStep),

				Expression.Label(labelLoop),

				Expression.IfThenElse(
					BinaryOperationExpression(loopScope, tStart, ExpressionType.OrElse,
						BinaryOperationExpression(loopScope, tStart, ExpressionType.AndAlso,
							ConvertExpression(loopScope.Runtime, tStart, BinaryOperationExpression(loopScope, tStart, ExpressionType.GreaterThan, stepVar, Expression.Constant(0, typeof(int))), typeof(bool)),
							ConvertExpression(loopScope.Runtime, tStart, BinaryOperationExpression(loopScope, tStart, ExpressionType.LessThanOrEqual, internLoopVar, endVar), typeof(bool))
						),
						BinaryOperationExpression(loopScope, tStart, ExpressionType.AndAlso,
							ConvertExpression(loopScope.Runtime, tStart, BinaryOperationExpression(loopScope, tStart, ExpressionType.LessThanOrEqual, stepVar, Expression.Constant(0, typeof(int))), typeof(bool)),
							ConvertExpression(loopScope.Runtime, tStart, BinaryOperationExpression(loopScope, tStart, ExpressionType.GreaterThanOrEqual, internLoopVar, endVar), typeof(bool))
						)
					),
					loopScope.ExpressionBlock,
					Expression.Goto(loopScope.BreakLabel)
				),
				Expression.Label(loopScope.ContinueLabel),

				Expression.Assign(internLoopVar, ConvertExpression(loopScope.Runtime, tStart, BinaryOperationExpression(loopScope, tStart, ExpressionType.Add, internLoopVar, stepVar), internLoopVar.Type)),

				Expression.Goto(labelLoop),
				Expression.Label(loopScope.BreakLabel)
			);
		} // func GenerateForLoop

		// An enumerable can itself be a Lua iterator (notably a callable table or
		// an overloaded method). Never probe it by calling it or consuming an item.
		private static bool CanEnumerate(object value)
		{
			if (value is string or ILuaValues or LuaTable or ILuaMethod)
				return false;
			if (value is DynamicObject)
				return value.GetType().GetMethod(nameof(DynamicObject.TryInvoke),
					new[] { typeof(InvokeBinder), typeof(object[]), typeof(object).MakeByRefType() })?.DeclaringType == typeof(DynamicObject);

			// A custom metaobject may bind invocation without exposing a TryInvoke method.
			return value is not IDynamicMetaObjectProvider || value is ExpandoObject;
		}

		private static IEnumerator StartForLoop(object source, out object iterator, out object state,
			out object control, out object close, out Type elementType)
		{
			state = control = close = elementType = null;
			iterator = source;
			// Read explicit result lists only. A CLR object[] is a single collection.
			if (source is ILuaValues values)
			{
				var args = LuaResult.RawValues(values);
				iterator = args.Length > 0 ? args[0] : null;
				if (args.Length > 1)
				{
					state = args[1];
					control = args.Length > 2 ? args[2] : null;
					close = args.Length > 3 ? args[3] : null;
					return null;
				}
			}

			if (iterator is not IEnumerable items || !CanEnumerate(iterator))
				return null;
			elementType = LuaStruct.ElementType(items);
			return ((IEnumerable)LuaStruct.CopySnapshot(items)).GetEnumerator() ?? throw new LuaRuntimeException(Properties.Resources.rsExpressionNotEnumerable, 1, true);
		}

		private static void DisposeEnumerator(object enumerator)
			=> (enumerator as IDisposable)?.Dispose();

		private static Expression GenerateForLoop(Scope iteratorScope, LoopScope loopScope, Token tStart, List<ParameterExpression> loopVars, Expression[] explist)
		{
			var funcType = explist.Length > 0 && typeof(Delegate).GetTypeInfo().IsAssignableFrom(explist[0].Type.GetTypeInfo())
				? explist[0].Type : typeof(object);
			var varTmp = iteratorScope.RegisterVariable(typeof(LuaResult), "#tmp");
			var varFunc = iteratorScope.RegisterVariable(funcType, "#f");
			var varState = iteratorScope.RegisterVariable(typeof(object), "#s");
			var varVar = iteratorScope.RegisterVariable(typeof(object), "#var");
			var varClose = iteratorScope.RegisterVariable(typeof(object), "(for state)");

			Expression Result(int index) => GetResultExpression(loopScope.Runtime, tStart, varTmp, index);

			// The first Lua result is also the control value. Keep it independent of
			// the loop local, which can be assigned to or captured by the body.
			for (var i = 0; i < loopVars.Count; i++)
				loopScope.InsertExpression(i, AssignLocal(loopScope, tStart, loopVars[i], loopVars.Count == 1 ? varVar : Result(i)));

			Expression step = Expression.Block(
				Expression.Assign(varTmp, InvokeExpression(loopScope, tStart, varFunc, InvokeResult.LuaResult,
					new ArgumentsList(varState, varVar), true)),
				Expression.Assign(varVar, Result(0)),
				Expression.IfThen(Expression.Equal(varVar, Expression.Constant(null, typeof(object))), Expression.Goto(loopScope.BreakLabel)));

			ParameterExpression enumerator = null;
			if (explist.Length == 1 && funcType == typeof(object))
			{
				enumerator = iteratorScope.RegisterVariable(typeof(IEnumerator), "#enumerator");
				var elementType = iteratorScope.RegisterVariable(typeof(Type), "#elementType");
				iteratorScope.AddExpression(Expression.Assign(enumerator, Expression.Call(typeof(Parser), nameof(StartForLoop), null,
					Lua.EnsureType(explist[0], typeof(object)), varFunc, varState, varVar, varClose, elementType)));

				// MoveNext controls termination even if Current is nil. Share the body
				// with Lua iteration so nested loops never duplicate generated code.
				var current = Expression.Property(enumerator, Lua.EnumeratorCurrentPropertyInfo);
				Expression read;
				if (loopVars.Count == 1)
					read = Expression.Assign(varVar, Expression.Condition(Expression.Equal(elementType, Expression.Constant(null, typeof(Type))),
						current, Expression.Call(typeof(LuaStruct), nameof(LuaStruct.Element), null, current, elementType)));
				else
				{
					// The expression compiler can reuse an IL local from an earlier loop,
					// including a borrowed Lua result. Start each loop with no owned buffer.
					var scratch = iteratorScope.RegisterVariable(typeof(LuaResult), "#components");
					iteratorScope.AddExpression(Expression.Assign(scratch, Expression.Constant(null, typeof(LuaResult))));
					read = Expression.Assign(varTmp, Expression.Call(typeof(LuaDeconstruction), nameof(LuaDeconstruction.Unpack), null,
						current, Expression.Constant(loopVars.Count), loopScope.Module ?? Expression.Constant(null, typeof(Assembly)),
						elementType, scratch, Expression.Constant(loopScope.Runtime.Extensions)));
				}
				step = Expression.IfThenElse(Expression.NotEqual(enumerator, Expression.Constant(null, typeof(IEnumerator))),
					Expression.Block(
						Expression.IfThen(Expression.Not(Expression.Call(enumerator, Lua.EnumeratorMoveNextMethodInfo)), Expression.Goto(loopScope.BreakLabel)),
						read),
					step);
			}
			else
			{
				iteratorScope.AddExpression(Expression.Assign(varTmp, GetLuaResultExpression(loopScope, tStart, explist)));
				iteratorScope.AddExpression(Expression.Assign(varFunc, ConvertExpression(loopScope.Runtime, tStart, Result(0), varFunc.Type)));
				iteratorScope.AddExpression(Expression.Assign(varState, Result(1)));
				iteratorScope.AddExpression(Expression.Assign(varVar, Result(2)));
				iteratorScope.AddExpression(Expression.Assign(varClose, Result(3)));
			}
			iteratorScope.RegisterClose(varClose);

			var loop = Expression.Block(Expression.Label(loopScope.ContinueLabel), step, loopScope.ExpressionBlock,
				Expression.Goto(loopScope.ContinueLabel), Expression.Label(loopScope.BreakLabel));
			iteratorScope.AddExpression(enumerator == null ? loop : Expression.TryFinally(loop,
				Expression.Call(typeof(Parser), nameof(DisposeEnumerator), null, enumerator)));
			iteratorScope.FinishLabels();
			return iteratorScope.ExpressionBlock;
		} // func GenerateForLoop

		private static void ParseBreak(Scope scope, ILuaLexer code)
		{
			var token = FetchToken(LuaToken.KwBreak, code);
			var target = scope.LookupLabel(null, csBreakLabel) ?? throw ParseError(token, "Break outside loop.");
			scope.AddExpression(Expression.Goto(target));

			// Optional semicolon
			FetchToken(LuaToken.Semicolon, code, true);
		} // func ParseBreak

		#endregion

		#region -- Parse Function, Lambda ---------------------------------------------

		private static void ParseFunction(Scope scope, ILuaLexer code, bool isLocal)
		{
			FetchToken(LuaToken.KwFunction, code);

			if (isLocal) // Local function, only one identifier is allowed
			{
				var t = FetchToken(LuaToken.Identifier, code);

				// A local function introduces its own binding before parsing its body for recursion.
				ParameterExpression funcVar = null;
				var exprFunction = ParseLamdaDefinition(scope, code, t.Value, false,
					typeDelegate => funcVar = scope.RegisterVariable(typeDelegate, t.Value)
				);
				scope.AddExpression(Expression.Assign(funcVar, exprFunction));
			}
			else // Function that is assigned to a table. A chain of identifiers is allowed.
			{
				Expression assignee = null;
				var tCurrent = FetchToken(LuaToken.Identifier, code);
				var memberName = tCurrent.Value;

				// Collect the chain of members
				while (code.Current.Typ == LuaToken.Dot)
				{
					code.Next();

					// Create the get-member for the current assignee
					assignee = ParseFunctionAddChain(scope, tCurrent, assignee, memberName);
					memberName = FetchToken(LuaToken.Identifier, code).Value;
				}
				// add a method to the table. methods get a hidden parameter and will bo marked
				var isMemberMethod = false;
				if (code.Current.Typ == LuaToken.Colon)
				{
					code.Next();

					// add the last member to the assignee chain
					assignee = ParseFunctionAddChain(scope, tCurrent, assignee, memberName);
					// fetch the method name
					memberName = FetchToken(LuaToken.Identifier, code).Value;
					isMemberMethod = true;
				}
				else
				{
					if (assignee is null)
					{
						// there was no member access, so try to find a local to assign to
						var local = scope.LookupExpression(memberName, tCurrent);
						if (local is ParameterExpression parameter)
						{
							scope.AddExpression(AssignLocal(scope, tCurrent, parameter, ParseLamdaDefinition(scope, code, memberName, false, null)));
							return;
						}

						assignee = scope.LookupExpression(csEnv, tCurrent); // create a global function
					}
				}

				// generate lambda
				scope.AddExpression(MemberSetExpression(scope, tCurrent, assignee, memberName, isMemberMethod, ParseLamdaDefinition(scope, code, memberName, isMemberMethod, null)));
			}
		} // proc ParseLamdaDefinition

		private static Expression ParseFunctionAddChain(Scope scope, Token tStart, Expression assignee, string memberName)
		{
			if (assignee is null)
			{
				var expr = scope.LookupExpression(memberName, tStart);
				if (expr is null)
					assignee = ParseFunctionAddChain(scope, tStart, scope.LookupExpression(csEnv, tStart), memberName);
				else
					assignee = expr;
			}
			else
				assignee = MemberGetExpression(scope, tStart, assignee, memberName);
			return assignee;
		} // proc ParseFunctionAddChain

		private static Expression ParseLamdaDefinition(Scope parent, ILuaLexer code, string name, bool hasSelfParameter, Action<Type> functionTypeCollected, CallbackSignature callbackSignature = null)
		{
			var parameters = new List<ParameterExpression>();
			var scope = new LambdaScope(parent);
			var start = code.Current.Start;

			// Parse the parameter list.
			FetchToken(LuaToken.BracketOpen, code);
			if (hasSelfParameter)
				parameters.Add(scope.RegisterParameter(typeof(object), "self"));

			var inferred = callbackSignature == null ? null : new List<(int Index, Token Name)>();
			if (code.Current.Typ == LuaToken.Identifier || code.Current.Typ == LuaToken.DotDotDot)
			{
				do
				{
					if (code.Current.Typ == LuaToken.DotDotDot)
					{
						code.Next();
						callbackSignature = null;
						ParseLamdaDefinitionArgList(scope, parameters);
						break;
					}

					if (code.LookAhead.Typ != LuaToken.Colon)
						inferred?.Add((parameters.Count, code.Current));
					ParseIdentifierAndType(scope, code, out var tName, out var typeArgument);
					parameters.Add(scope.RegisterLuaParameter(typeArgument, tName));
				} while (FetchToken(LuaToken.Comma, code, true) != null);
			}
			FetchToken(LuaToken.BracketClose, code);

			if (callbackSignature != null)
			{
				var expected = callbackSignature.Parameters;
				if (parameters.Count != expected.Length || parameters.Select(p => p.Name).Distinct().Count() != parameters.Count)
					callbackSignature = null;
				else
				{
					// Reference parameters already bind contravariantly. Keep their dynamic
					// storage so Lua code can still assign values of unrelated types.
					foreach (var (index, token) in inferred)
					{
						var type = expected[index].ParameterType;
						if (type.IsValueType)
							parameters[index] = callbackSignature.Register(scope, index, token);
					}
				}
			}

			// An action discards the Lua result after evaluating every return expression.
			var discardResult = false;
			var objectCallback = callbackSignature?.ReturnType == typeof(object);
			if (code.Current.Typ == LuaToken.Colon)
			{
				var t = code.Current;
				code.Next();
				var typeResult = ParseType(scope, code, true);
				if (typeResult.Type.IsByRefLike)
					throw ParseError(t, "Cannot return a scoped view from a Lua function.");
				if (objectCallback && typeResult == typeof(object))
					scope.SetObjectCallback();
				else
					scope.SetLuaReturnType(typeResult);
			}
			else if (objectCallback)
				scope.SetObjectCallback();
			else if (callbackSignature != null && callbackSignature.ReturnType != typeof(void) &&
				!callbackSignature.ReturnType.IsAssignableFrom(typeof(LuaResult)))
				scope.SetLuaReturnType(callbackSignature.ReturnType);
			else
			{
				discardResult = callbackSignature?.ReturnType == typeof(void);
				scope.ResetReturnLabel(typeof(LuaResult), Expression.Property(null, Lua.ResultEmptyPropertyInfo));
			}

			// Preserve the declared CLR delegate signature for host callbacks.
			var signature = parameters.Select(p => scope.GetStructType(p) ?? p.Type).ToArray();
			var resultType = discardResult ? typeof(void) : scope.StructReturnType ?? scope.ReturnType;
			var functionType = Expression.GetDelegateType(signature.Append(resultType).ToArray());
			functionTypeCollected?.Invoke(functionType);

			// Parse the function body.
			ParseBlock(scope, code);

			var varargs = parameters.Count != 0 && parameters[^1].Name == csArgListP;
			var source = new LuaSource(start.FileName, start.Line, code.Current.Start.Line, parameters.Count - (varargs ? 1 : 0), varargs);
			FetchToken(LuaToken.KwEnd, code);
			var lambda = Expression.Lambda(
				source.Track(scope.CallFrame, discardResult ? Expression.Block(scope.ExpressionBlock, Expression.Empty()) : scope.ExpressionBlock),
				(parent.EmitDebug & LuaDebugLevel.RegisterMethods) == LuaDebugLevel.RegisterMethods ? Lua.RegisterUniqueName(name) : name,
				parameters);
			var registered = parent.Runtime.AllowsDump(parent.Options)
				? Expression.Call(Expression.Constant(parent.Runtime), nameof(Lua.RegisterDumpFunction), new[] { lambda.Type }, lambda, Expression.Constant(source))
				: Expression.Call(typeof(LuaEmit), nameof(LuaEmit.RegisterLuaFunction), new[] { lambda.Type }, lambda, Expression.Constant(source));
			if (functionType == lambda.Type)
				return registered;

			// Lua calls retain boxed aliases. Only a CLR caller crosses the by-value boundary.
			var body = Expression.Variable(lambda.Type);
			var args = parameters.Select((p, i) => Expression.Parameter(signature[i], p.Name)).ToArray();
			var invoke = Expression.Invoke(body, args.Select((p, i) => Lua.EnsureType(p, parameters[i].Type)));
			var callback = Expression.Lambda(functionType, Lua.EnsureType(invoke, resultType), args);
			return Expression.Block(new[] { body }, Expression.Assign(body, registered),
				Expression.Call(typeof(LuaStruct), nameof(LuaStruct.Callback), new[] { functionType }, callback, body));
		} // proc ParseLamdaDefinition

		private static void ParseLamdaDefinitionArgList(LambdaScope scope, List<ParameterExpression> parameters)
		{
			var paramArgList = scope.RegisterParameter(typeof(object[]), csArgListP);
			var varArgList = scope.RegisterVariable(typeof(LuaVarArg), csArgList);
			parameters.Add(paramArgList);
			scope.AddExpression(Expression.Assign(varArgList, Expression.New(Lua.VarArgConstructorInfoArgN, paramArgList)));
		} // proc ParseLamdaDefinitionArgList

		#endregion

		#region -- Parse TableConstructor ---------------------------------------------

		private static Expression ParseTableConstructor(Scope scope, ILuaLexer code)
		{
			// table ::= '{' [field] { fieldsep field } [fieldsep] '}'
			// fieldsep ::= ',' | ';'
			FetchToken(LuaToken.BracketCurlyOpen, code);

			if (code.Current.Typ != LuaToken.BracketCurlyClose)
			{
				var index = 1;
				var scopeTable = new Scope(scope);

				// Create the variable for the table
				var tableVar = scopeTable.RegisterVariable(typeof(LuaTable), "#table");

				var fieldCount = 1;
				ParseTableField(tableVar, scopeTable, code, ref index);

				// collect more table fields
				while (code.Current.Typ == LuaToken.Comma || code.Current.Typ == LuaToken.Semicolon)
				{
					code.Next();

					// Optional last separator
					if (code.Current.Typ == LuaToken.BracketCurlyClose)
						break;

					fieldCount++;
					ParseTableField(tableVar, scopeTable, code, ref index);
				}

				// List fields reserve Lua array slots even if their values are nil.
				// A dynamic final field adjusts this count in RtTableSetObjects.
				scopeTable.InsertExpression(0, Expression.Assign(tableVar,
					CreateTableExpression(index - 1, fieldCount - (index - 1))));
				scopeTable.AddExpression(tableVar);
				scopeTable.ExpressionBlockType = typeof(LuaTable);

				// Closing bracket
				FetchToken(LuaToken.BracketCurlyClose, code);

				return scopeTable.ExpressionBlock;
			}
			else
			{
				FetchToken(LuaToken.BracketCurlyClose, code);
				return CreateTableExpression(0, 0);
			}
		} // func ParseTableConstructor

		private static void ParseTableField(ParameterExpression tableVar, Scope scope, ILuaLexer code, ref int iIndex)
		{
			// field ::= '[' exp ']' '=' exp | Name '=' exp | exp
			if (code.Current.Typ == LuaToken.BracketSquareOpen)
			{
				// Parse the index
				code.Next();
				var index = ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug);
				FetchToken(LuaToken.BracketSquareClose, code);
				FetchToken(LuaToken.Assign, code);

				// Expression that results in a value
				scope.AddExpression(
					IndexSetExpression(scope, code.Current, tableVar, new Expression[] { index },
						ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug)
					)
				);
			}
			else if (code.Current.Typ == LuaToken.Identifier && code.LookAhead.Typ == LuaToken.Assign)
			{
				// Read the identifier
				var tokenMember = code.Current;
				code.Next();
				FetchToken(LuaToken.Assign, code);

				// Expression
				scope.AddExpression(
					IndexSetExpression(scope, code.Current, tableVar, new Expression[] { Expression.Constant(tokenMember.Value) },
						ParseExpression(scope, code, InvokeResult.Object, scope.EmitExpressionDebug)
					)
				);
			}
			else
			{
				var tStart = code.Current;
				var expr = ParseExpression(scope, code, InvokeResult.None, scope.EmitExpressionDebug);

				// Last assign, enroll parameter
				if (code.Current.Typ == LuaToken.BracketCurlyClose && LuaEmit.IsDynamicType(expr.Type))
				{
					scope.AddExpression(
						Expression.Call(Lua.TableSetObjectsMethod,
							tableVar,
							Expression.Call(typeof(LuaStruct), nameof(LuaStruct.TableOperand), null, Lua.EnsureType(expr, typeof(object))),
							Expression.Constant(iIndex++, typeof(int))
						)
					);
				}
				else // Normal index set
				{
					scope.AddExpression(
						IndexSetExpression(scope, code.Current, tableVar, new Expression[] { Expression.Constant(iIndex++, typeof(object)) }, expr)
					);
				}
			}
		} // proc ParseTableField

		private static Expression CreateTableExpression(int fields, int keyedFields)
			=> Expression.Call(typeof(LuaTable), nameof(LuaTable.Create), null,
				Expression.Constant(fields), Expression.Constant(keyedFields));

		#endregion

		#region -- FetchToken, ParseError ---------------------------------------------

		public static Token FetchToken(LuaToken typ, ILuaLexer code, bool isOptional = false)
		{
			if (code.Current.Typ == typ)
			{
				var t = code.Current;
				code.Next();
				return t;
			}
			else if (isOptional)
				return null;
			else
				throw ParseError(code, String.Format(Properties.Resources.rsParseUnexpectedToken, LuaLexer.GetTokenName(code.Current.Typ), LuaLexer.GetTokenName(typ)));
		} // proc FetchToken

		public static LuaParseException ParseError(Token start, string message)
			=> new LuaParseException(start.Start, message, null);

		private static Exception ParseError(ILuaLexer code, string message = null)
		{
			switch (code.Current.Typ)
			{
				case LuaToken.InvalidString:
					return ParseError(code.Current, code.Current is InvalidEscapeToken escape
						? escape.Message : Properties.Resources.rsParseInvalidString);
				case LuaToken.InvalidStringOpening:
					return ParseError(code.Current, Properties.Resources.rsParseInvalidStringOpening);
				case LuaToken.InvalidComment:
					return ParseError(code.Current, Properties.Resources.rsParseInvalidComment);
				case LuaToken.InvalidChar:
					return ParseError(code.Current, Properties.Resources.rsParseInvalidChar);
				default:
					return ParseError(code.Current, message ?? "Invalid message.");
			}
		} // func ParseError

		#endregion

		#region -- ExpressionToString -------------------------------------------------

		private static PropertyInfo propertyDebugView = null;

		public static string ExpressionToString(Expression expr)
		{
			if (propertyDebugView is null)
				propertyDebugView = typeof(Expression).GetTypeInfo().FindDeclaredProperty("DebugView", ReflectionFlag.NoException | ReflectionFlag.NonPublic | ReflectionFlag.Instance);

			return (string)propertyDebugView.GetValue(expr, null);
		} // func ExpressionToString

		#endregion
	} // class Parser

	#endregion
}
