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
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Neo.IronLua
{
	#region -- class LuaFile ----------------------------------------------------------

	/// <summary>Lua compatible file access.</summary>
	public class LuaFile : IDisposable
	{
		private readonly object syncLock = new object();
		private readonly TextReader tr;
		private readonly TextWriter tw;
		private bool isClosed = false;

		#region -- Ctor/Dtor ----------------------------------------------------------

		/// <summary></summary>
		/// <param name="tr"></param>
		/// <param name="tw"></param>
		public LuaFile(TextReader tr, TextWriter tw)
		{
			this.tr = tr;
			this.tw = tw;

			if (tr == null && tw == null)
				throw new ArgumentNullException();
		} // ctor

		/// <summary></summary>
		~LuaFile()
		{
			Dispose(false);
		} // ctor

		/// <summary>Closes the file stream</summary>
		public void Dispose()
		{
			Dispose(true);
			GC.SuppressFinalize(this);
		} // proc Dispose

		/// <summary></summary>
		/// <param name="disposing"></param>
		protected virtual void Dispose(bool disposing)
		{
			if (disposing)
			{
				flush();
				lock (syncLock)
				{
					isClosed = true;
					tr?.Dispose();
					tw?.Dispose();
				}
			}
			else
			{
				lock (syncLock)
					isClosed = true;
			}
		} // proc Dispose

		/// <summary></summary>
		/// <returns></returns>
		public virtual LuaResult close()
		{
			if (!isClosed)
				Dispose();
			return LuaResult.Empty;
		} // func close

		/// <summary></summary>
		public virtual void flush()
		{
			lock (syncLock)
			{
				tw?.Flush();
				DiscardBufferedData();
			}
		} // proc flush

		private void DiscardBufferedData()
		{
			if (tr is StreamReader sr)
				sr.DiscardBufferedData();
		} // proc DiscardBufferedData

		#endregion

		#region -- Read, Lines --------------------------------------------------------

		private string ReadNumber()
		{
			var state = 0;
			var sb = new StringBuilder();
			while (true)
			{
				var charIndex = tr.Read();
				var c = charIndex == -1 ? '\0' : (char)charIndex;
				switch (state)
				{
					case 0:
						if (c == '\0')
							return sb.ToString();
						else if (c == '+' || c == '-' || Char.IsNumber(c))
							state = 60;
						else
							return sb.ToString();
						break;
					#region -- 60 Number --------------------------------------------------------
					case 60:
						if (c == 'x' || c == 'X')
						{
							state = 70;
						}
						else
							goto case 61;
						break;
					case 61:
						if (c == '.')
							state = 62;
						else if (c == 'e' || c == 'E')
							state = 63;
						else if (c >= '0' && c <= '9')
							state = 61;
						else
							return sb.ToString();
						break;
					case 62:
						if (c == 'e' || c == 'E')
							state = 63;
						else if (c >= '0' && c <= '9')
							state = 62;
						else
							return sb.ToString();
						break;
					case 63:
						if (c == '-' || c == '+')
							state = 64;
						else if (c >= '0' && c <= '9')
							state = 64;
						else
							return sb.ToString();
						break;
					case 64:
						if (c >= '0' && c <= '9')
							state = 64;
						else
							return sb.ToString();
						break;
					#endregion
					#region -- 70 HexNumber -----------------------------------------------------
					case 70:
						if (c == '.')
							state = 71;
						else if (c == 'p' || c == 'P')
							state = 72;
						else if (c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F')
							state = 70;
						else
							return sb.ToString();
						break;
					case 71:
						if (c == 'p' || c == 'P')
							state = 72;
						else if (c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F')
							state = 71;
						else
							return sb.ToString();
						break;
					case 72:
						if (c == '-' || c == '+')
							state = 73;
						else if (c >= '0' && c <= '9')
							state = 73;
						else
							return sb.ToString();
						break;
					case 73:
						if (c >= '0' && c <= '9')
							state = 73;
						else
							return sb.ToString();
						break;
						#endregion
				}
				sb.Append(c);
			}
		} // proc ReadNumber

		private bool IsFileIndex(object v)
		{
			if (v == null)
				return false;

			var tc = LuaEmit.GetTypeCode(v.GetType());
			return v is LuaInteger || tc >= LuaEmitTypeCode.SByte && tc <= LuaEmitTypeCode.UInt32;
		} // func IsFileIndex

		private object ReadFormat(object fmt)
		{
			if (IsFileIndex(fmt))
			{
				if (IsEndOfStream)
					return null;
				else
				{
					var charCount = Convert.ToInt32(fmt);
					if (charCount == 0)
						return String.Empty;
					else
					{
						var b = new char[charCount];
						var readed = tr.Read(b, 0, charCount);
						return new string(b, 0, readed);
					}
				}
			}
			else if (fmt is string fmtString)
			{
				if (fmtString.Length > 0 && fmtString[0] == '*')
					fmtString = fmtString.Substring(1);

				if (fmtString == "n")
				{
					return Lua.RtParseNumber(ReadNumber(), true, false);
				}
				else if (fmtString == "a")
				{
					if (IsEndOfStream)
						return String.Empty;
					else
						return tr.ReadToEnd();
				}
				else if (fmtString == "l" || fmtString == "L")
					return tr.ReadLine();
				else
					return null;
			}
			else
				return null;
		} // func ReadFormat

		/// <summary>Returns an iterator that borrows this file.</summary>
		public LuaResult lines(params object[] args)
			=> CreateLinesIterator(args, false);

		internal LuaResult CreateLinesIterator(object[] formats, bool closeOnEnd)
		{
			if (IsClosed)
				throw new LuaRuntimeException("attempt to use a closed file", 1, true);

			LuaResult Next(object state, object control)
			{
				if (IsClosed)
					throw new LuaRuntimeException("file is already closed", 1, true);

				var values = read(formats);
				if (values[0] != null)
					return values;

				if (closeOnEnd)
					close();
				if (values[1] is string message)
					throw new LuaRuntimeException(message, 1, true);
				return LuaResult.Empty;
			}

			// Only io.lines(filename) supplies a fourth value for early loop exits.
			Func<object, object, LuaResult> iterator = Next;
			return closeOnEnd ? new LuaResult(iterator, null, null, this) : new LuaResult(iterator);
		}

		/// <summary></summary>
		/// <param name="args"></param>
		/// <returns></returns>
		public LuaResult read(params object[] args)
		{
			if (tr == null)
				return new LuaResult(null, Properties.Resources.rsFileNotReadable);

			lock (syncLock)
			{
				try
				{
					tw?.Flush();

					if (args == null || args.Length == 0)
						return new LuaResult(tr.ReadLine());
					else
					{
						var r = new object[args.Length];

						for (var i = 0; i < args.Length; i++)
						{
							r[i] = ReadFormat(args[i]);
							if (r[i] == null)
								return new LuaResult(r[..(i + 1)]);
						}

						return new LuaResult(r);
					}
				}
				catch (Exception e)
				{
					return new LuaResult(null, e.Message);
				}
			}
		} // func read

		#endregion

		#region -- Write, Seek --------------------------------------------------------

		/// <summary></summary>
		/// <param name="args"></param>
		/// <returns></returns>
		public LuaResult write(params object[] args)
		{
			if (tw == null)
				return new LuaResult(null, Properties.Resources.rsFileNotWriteable);

			lock (syncLock)
			{
				try
				{
					if (args != null || args.Length > 0)
					{
						for (var i = 0; i < args.Length; i++)
						{
							var v = args[i];
							if (v != null)
								tw.Write((string)Lua.RtConvertValue(v, typeof(string)));
						}

						DiscardBufferedData();
					}
					return new LuaResult(this);
				}
				catch (Exception e)
				{
					return new LuaResult(null, e.Message);
				}
			}
		} // func write

		/// <summary></summary>
		/// <param name="whence"></param>
		/// <param name="offset"></param>
		/// <returns></returns>
		public virtual LuaResult seek(string whence, long offset = 0)
			=> new LuaResult(null, Properties.Resources.rsFileNotSeekable);

		#endregion

		/// <summary></summary>
		/// <param name="mode"></param>
		/// <param name="size"></param>
		public void setvbuf(string mode, int size = 0)
		{
		} // proc setvbuf

		/// <summary>Is the end of stream reached.</summary>
		public bool IsEndOfStream
			=> isClosed || tr.Peek() == -1;

		/// <summary>Is the file closed.</summary>
		public bool IsClosed => isClosed;

		/// <summary>Access to the internal TextReader.</summary>
		public TextReader TextReader => tr;
		/// <summary>Access to the internal TextWriter.</summary>
		public TextWriter TextWriter => tw;
		/// <summary>Length of the file.</summary>
		public virtual long Length => -1;
	} // class LuaFile

	#endregion

	#region -- class LuaFileStream ----------------------------------------------------

	/// <summary></summary>
	public class LuaFileStream : LuaFile
	{
		private readonly Stream src;

		#region -- Ctor/Dtor ----------------------------------------------------------

		/// <summary></summary>
		/// <param name="src"></param>
		/// <param name="tr"></param>
		/// <param name="tw"></param>
		protected LuaFileStream(Stream src, StreamReader tr, StreamWriter tw)
			: base(tr, tw)
		{
			this.src = src ?? throw new ArgumentNullException(nameof(src));
		} // ctor

		/// <summary></summary>
		/// <param name="disposing"></param>
		protected override void Dispose(bool disposing)
		{
			try
			{
				base.Dispose(disposing);
			}
			finally
			{
				if (disposing)
					src?.Dispose();
			}
		} // proc Dispose

		#endregion

		#region -- flush, seek --------------------------------------------------------

		/// <summary>Invoke filestream flush.</summary>
		public override void flush()
		{
			base.flush();
			src.Flush();
		} // proc flush

		/// <summary>Seek implementation.</summary>
		/// <param name="whence"></param>
		/// <param name="offset"></param>
		/// <returns></returns>
		public override LuaResult seek(string whence, long offset = 0)
		{
			if (src == null || !src.CanSeek)
				return seek(whence, offset);

			lock (this)
			{
				try
				{
					SeekOrigin origin;

					flush();

					if (whence == "set")
						origin = SeekOrigin.Begin;
					else if (whence == "end")
						origin = SeekOrigin.End;
					else
						origin = SeekOrigin.Current;

					return new LuaResult(src.Seek(offset, origin));
				}
				catch (Exception e)
				{
					return new LuaResult(null, e.Message);
				}
			}
		} // func seek

		/// <summary>Length of the file</summary>
		public override long Length { get { flush(); return src.Length; } }

		#endregion

		#region -- OpenFile -----------------------------------------------------------

		/// <summary>Creates a new lua compatible file access.</summary>
		/// <param name="fileName">Name of the file</param>
		/// <param name="mode">mode</param>
		/// <param name="encoding"></param>
		public static LuaFile OpenFile(string fileName, string mode, Encoding encoding)
		{
			if (String.IsNullOrEmpty(mode))
				throw new ArgumentNullException(nameof(mode));

			var fileMode = FileMode.Open;
			var fileAccess = (FileAccess)0;

			// interpret mode
			var i = 0;
			while (i < mode.Length)
			{
				var c = mode[i];
				var isExtend = i < mode.Length - 1 && mode[i + 1] == '+';
				switch (c)
				{
					case 'r':
						fileAccess |= FileAccess.Read; // "r": read mode
						if (isExtend) // "r+": update mode, all previous data is preserved;
						{
							fileAccess |= FileAccess.Write;
						}
						break;
					case 'w':
						fileAccess |= FileAccess.Write;
						if (isExtend)
							fileMode = FileMode.Create; // "w+": update mode, all previous data is erased;
						else
							fileMode = FileMode.OpenOrCreate; // "w": write mode
						break;
					case 'a': // "a": append mode
						fileAccess |= FileAccess.Write;
						fileMode = FileMode.Append;
						// not supported:
						// "a+": append update mode, previous data is preserved, writing is only allowed at the end of file.
						break;
					case 'b':
						break;
					default:
						throw new ArgumentException("mode", "Invalid mode format.");
				}
				i++;
				if (isExtend)
					i++;
			}

			// open the file
			return OpenFile(fileName, encoding, fileMode, fileAccess);
		} // proc OpenFile

		/// <summary>Creates a new lua compatible file access.</summary>
		/// <param name="fileName">Name of the file.</param>
		/// <param name="encoding">Encoding for the text access.</param>
		/// <param name="fileMode">Open mode</param>
		/// <param name="fileAccess">Access mode.</param>
		/// <returns></returns>
		public static LuaFile OpenFile(string fileName, Encoding encoding, FileMode fileMode, FileAccess fileAccess)
			=> OpenFile(new FileStream(fileName, fileMode, fileAccess, (fileAccess & FileAccess.Write) != 0 ? FileShare.None : FileShare.Read), encoding);

		/// <summary>Creates a new lua compatible file access.</summary>
		/// <param name="src">File stream.</param>
		/// <param name="encoding">Encoding for the text access.</param>
		/// <returns></returns>
		public static LuaFile OpenFile(Stream src, Encoding encoding = null)
		{
			return new LuaFileStream(src,
				src.CanRead ? new StreamReader(src, encoding ?? Encoding.UTF8, true, 1024, true) : null,
				src.CanWrite ? new StreamWriter(src, encoding ?? Encoding.UTF8, 1024, true) : null
			);
		} // func OpenFile

		#endregion
	} // class LuaFileStream

	#endregion

	#region -- class LuaTempFile ------------------------------------------------------

	/// <summary>Create a temp file, will be deteted on close.</summary>
	public class LuaTempFile : LuaFileStream
	{
		private readonly string fileName;

		/// <summary></summary>
		/// <param name="fileName"></param>
		/// <param name="src"></param>
		/// <param name="tr"></param>
		/// <param name="tw"></param>
		protected LuaTempFile(string fileName, FileStream src, StreamReader tr, StreamWriter tw)
			: base(src, tr, tw)
		{
			this.fileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
		} // ctor

		/// <summary></summary>
		/// <param name="disposing"></param>
		protected override void Dispose(bool disposing)
		{
			base.Dispose(disposing);
			try { File.Delete(fileName); }
			catch { }
		} // proc Dispose

		/// <summary>Create the temp file.</summary>
		/// <param name="fileName"></param>
		/// <param name="encoding"></param>
		/// <returns></returns>
		public static LuaFile Create(string fileName, Encoding encoding)
		{
			var src = new FileStream(fileName, FileMode.Create, FileAccess.ReadWrite);
			return new LuaTempFile(fileName, src,
				new StreamReader(src, encoding, leaveOpen: true),
				new StreamWriter(src, encoding, leaveOpen: true));
		} // func Create
	} // class LuaTempFile

	#endregion

	#region -- class LuaFileProcess ---------------------------------------------------

	/// <summary></summary>
	internal sealed class LuaFileProcess : LuaFile
	{
		private readonly Process process;
		private LuaResult exitResult = LuaResult.Empty;

		internal LuaFileProcess(Process process, bool doStandardOutputRedirected, bool doStandardInputRedirected)
			: base(doStandardOutputRedirected ? process.StandardOutput : null, doStandardInputRedirected ? process.StandardInput : null)
		{
			this.process = process ?? throw new ArgumentNullException(nameof(process));
		} // ctor

		protected override void Dispose(bool disposing)
		{
			if (!disposing)
			{
				base.Dispose(false);
				return;
			}

			if (IsClosed)
				return;

			using (process)
			{
				// Close the pipes first so a child waiting for stdin can finish.
				base.Dispose(true);
				exitResult = LuaLibraryOS.WaitForExit(process);
			}
		} // proc Dispose

		public override LuaResult close()
		{
			base.close();
			return exitResult;
		} // func close
	} // class LuaFileProcess

	#endregion
}
