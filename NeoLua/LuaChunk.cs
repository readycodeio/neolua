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
using System.Reflection;

namespace Neo.IronLua
{
	// Both a normal table and load's existing closure supply these values.
	// An explicit _ENV changes the globals without changing the loader's module.
	internal interface ILuaChunkEnvironment
	{
		LuaTable Environment { get; }
		Assembly Module { get; }
	}

	#region -- class LuaChunk ---------------------------------------------------------

	/// <summary>Represents the compiled chunk.</summary>
	public class LuaChunk
	{
		private readonly Lua lua;
		private readonly string name;
		private Delegate chunk = null;
		internal bool AllowsDump { get; set; }

		/// <summary>Create the chunk</summary>
		/// <param name="lua">Attached runtime</param>
		/// <param name="name">Name of the chunk</param>
		/// <param name="chunk"></param>
		protected internal LuaChunk(Lua lua, string name, Delegate chunk)
		{
			this.lua = lua;
			this.name = name;
			this.chunk = chunk;
		} // ctor

		/// <summary>Assign a methodname with the current chunk.</summary>
		/// <param name="name">unique method name</param>
		protected void RegisterMethod(string name)
			=> Lua.RegisterMethod(name, this);

		/// <summary>Gets for the StackFrame the position in the source file.</summary>
		/// <param name="method"></param>
		/// <param name="ilOffset"></param>
		/// <returns></returns>
		protected internal virtual ILuaDebugInfo GetDebugInfo(MethodBase method, int ilOffset)
			=> null;

		/// <summary>Executes the Chunk on the given Environment</summary>
		/// <param name="env"></param>
		/// <param name="callArgs"></param>
		/// <returns></returns>
		public LuaResult Run(LuaTable env, params object[] callArgs)
			=> RunInModule(env, callArgs);

		internal LuaResult RunInModule(ILuaChunkEnvironment env, object[] callArgs)
		{
			if (!IsCompiled)
				throw new ArgumentException(Properties.Resources.rsChunkNotCompiled, "chunk");

			// Host re-entry into a separate script starts with no active handler.
			using var scope = new LuaErrorScope(null);
			using var dumpScope = new Lua.DumpScope(this);
			Lua.RunPendingFinalizers();
			if ((callArgs == null || callArgs.Length == 0) && chunk is Func<ILuaChunkEnvironment, LuaResult> run)
				return run(env) ?? new LuaResult((object)null);
			if (callArgs?.Length == 1 && callArgs[0] is object[] values && chunk is Func<ILuaChunkEnvironment, object[], LuaResult> varargs)
				return varargs(env, values) ?? new LuaResult((object)null);

			var args = new object[1 + (callArgs?.Length ?? 0)];
			args[0] = env;
			if (callArgs != null)
				Array.Copy(callArgs, 0, args, 1, callArgs.Length);

			try
			{
				var r = chunk.DynamicInvoke(args);
				return r as LuaResult ?? LuaResult.FromValue(r);
			}
			catch (TargetInvocationException e)
			{
				throw e.InnerException; // Rethrow the original error without the reflection wrapper.
			}
		} // proc Run

		/// <summary>Returns the associated LuaEngine</summary>
		public Lua Lua => lua;
		/// <summary>Set or get the compiled script.</summary>
		protected internal Delegate Chunk { get => chunk; set => chunk = value; }

		/// <summary>Name of the compiled chunk.</summary>
		public string ChunkName => name;

		/// <summary>Is the chunk compiled and executable.</summary>
		public bool IsCompiled => chunk != null;
		/// <summary>Is the chunk compiled with debug infos</summary>
		public virtual bool HasDebugInfo => false;

		/// <summary>Returns the declaration of the compiled chunk.</summary>
		public MethodInfo Method => chunk?.GetMethodInfo();

		/// <summary>Size in IL bytes, 0 for an empty chunk, or -1 if unavailable.</summary>
		public virtual int Size => chunk == null ? 0 : ReadyM.Emit.ILMethod.GetCodeSize(chunk.Method);
	} // class LuaChunk

	#endregion
}
