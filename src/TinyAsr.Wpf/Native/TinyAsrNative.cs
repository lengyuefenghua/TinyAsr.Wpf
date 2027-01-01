using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyAsr.Wpf.Native
{
    /// <summary>
    /// tinyasr.dll 的 C API 封装（include/tinyasr.h）。
    /// DLL 由 GitHub Actions 从 tinyasr commit 39021c53 以 cdylib + c-api 构建。
    /// 约定：返回的 const char* 只在下次调用同一对象前有效，这里都立刻拷贝成托管字符串。
    /// </summary>
    public static class TinyAsrNative
    {
        private const string Dll = "tinyasr.dll";
        private const int ErrLen = 1024;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern uint tinyasr_version();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr tinyasr_load_file(byte[] asrPath, byte[] vadPath, byte[] err, UIntPtr errLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern void tinyasr_set_threads(IntPtr models, uint threads);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern void tinyasr_free(IntPtr models);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern uint tinyasr_lang_count(IntPtr models);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr tinyasr_lang(IntPtr models, uint index);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr tinyasr_session_new(IntPtr models, byte[] lang, IntPtr clock, uint beam, int lowCpu, byte[] err, UIntPtr errLen);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr tinyasr_session_push(IntPtr session, float[] pcm, UIntPtr n);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr tinyasr_session_finish(IntPtr session);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern void tinyasr_session_free(IntPtr session);

        public static uint Version()
        {
            return tinyasr_version();
        }

        public static IntPtr LoadFile(string asrPath, string vadPath, out string error)
        {
            var err = new byte[ErrLen];
            IntPtr m = tinyasr_load_file(Utf8Z(asrPath), Utf8Z(vadPath), err, (UIntPtr)err.Length);
            error = m == IntPtr.Zero ? ErrToString(err) : null;
            return m;
        }

        public static void SetThreads(IntPtr models, uint threads)
        {
            tinyasr_set_threads(models, threads);
        }

        public static void FreeModels(IntPtr models)
        {
            if (models != IntPtr.Zero) tinyasr_free(models);
        }

        public static string[] GetLangs(IntPtr models)
        {
            uint count = tinyasr_lang_count(models);
            var langs = new string[count];
            for (uint i = 0; i < count; i++)
            {
                langs[i] = PtrToUtf8(tinyasr_lang(models, i)) ?? "";
            }
            return langs;
        }

        public static IntPtr SessionNew(IntPtr models, string lang, uint beam, int lowCpu, out string error)
        {
            var err = new byte[ErrLen];
            IntPtr s = tinyasr_session_new(models, Utf8Z(lang), IntPtr.Zero, beam, lowCpu, err, (UIntPtr)err.Length);
            error = s == IntPtr.Zero ? ErrToString(err) : null;
            return s;
        }

        public static string SessionPush(IntPtr session, float[] pcm, int count)
        {
            IntPtr p = tinyasr_session_push(session, pcm, (UIntPtr)(uint)count);
            return PtrToUtf8(p) ?? "[]";
        }

        public static string SessionFinish(IntPtr session)
        {
            IntPtr p = tinyasr_session_finish(session);
            return PtrToUtf8(p) ?? "[]";
        }

        public static void SessionFree(IntPtr session)
        {
            if (session != IntPtr.Zero) tinyasr_session_free(session);
        }

        private static byte[] Utf8Z(string s)
        {
            var body = Encoding.UTF8.GetBytes(s ?? "");
            var z = new byte[body.Length + 1];
            Buffer.BlockCopy(body, 0, z, 0, body.Length);
            return z;
        }

        private static string ErrToString(byte[] err)
        {
            int n = Array.IndexOf(err, (byte)0);
            if (n < 0) n = err.Length;
            return Encoding.UTF8.GetString(err, 0, n);
        }

        private static string PtrToUtf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            if (len == 0) return "";
            var buf = new byte[len];
            Marshal.Copy(p, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }
    }
}
