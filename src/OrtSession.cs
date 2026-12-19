using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Recolor
{
    // Windows x64, ONNX Runtime 1.16+. One float tensor in and one float tensor out.
    // Indexes below are the zero-based slots in the append-only OrtApi C interface.
    // https://github.com/microsoft/onnxruntime/blob/v1.16.3/include/onnxruntime/core/session/onnxruntime_c_api.h
    internal sealed class OrtSession : IDisposable
    {
        [DllImport("onnxruntime.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory |
            DllImportSearchPath.System32 | DllImportSearchPath.UseDllDirectoryForDependencies)]
        private static extern IntPtr OrtGetApiBase();

        private delegate IntPtr GetApi(uint version);
        private delegate IntPtr GetMessage(IntPtr status);
        private delegate IntPtr CreateEnv(int level, [MarshalAs(UnmanagedType.LPStr)] string id, out IntPtr env);
        private delegate IntPtr DisableTelemetry(IntPtr env);
        private delegate IntPtr CreateSession(IntPtr env, [MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr options, out IntPtr session);
        private delegate IntPtr Create(out IntPtr obj);
        private delegate IntPtr SetOption(IntPtr options, int value);
        private delegate IntPtr GetSize(IntPtr obj, out UIntPtr size);
        private delegate IntPtr GetTypeInfo(IntPtr session, UIntPtr index, out IntPtr info);
        private delegate IntPtr GetName(IntPtr session, UIntPtr index, IntPtr allocator, out IntPtr name);
        private delegate IntPtr GetPointer(IntPtr obj, out IntPtr ptr);
        private delegate IntPtr GetElementType(IntPtr info, out int type);
        private delegate IntPtr GetDimensions(IntPtr info, [Out] long[] dims, UIntPtr count);
        private delegate IntPtr CreateTensor(IntPtr allocator, [In] long[] dims, UIntPtr rank, int type, out IntPtr tensor);
        private delegate IntPtr Evaluate(IntPtr session, IntPtr runOptions, ref IntPtr inName, ref IntPtr input,
            UIntPtr inputCount, ref IntPtr outName, UIntPtr outputCount, ref IntPtr output);
        private delegate IntPtr Free(IntPtr allocator, IntPtr ptr);
        private delegate void Release(IntPtr ptr);

        private readonly object sync = new object();
        private readonly IntPtr api;
        private IntPtr env, session, allocator, inputName, outputName;
        private const int FloatType = 1;
        internal string InputName { get; private set; }
        internal string OutputName { get; private set; }
        internal long[] InputShape { get; private set; }
        internal long[] OutputShape { get; private set; }

        private T Bind<T>(int slot) where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(api, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        private static string Utf8(IntPtr ptr)
        {
            int length = 0;
            while (Marshal.ReadByte(ptr, length) != 0) length++;
            byte[] bytes = new byte[length];
            Marshal.Copy(ptr, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        private void Check(IntPtr status)
        {
            if (status == IntPtr.Zero) return;
            try { throw new InvalidOperationException("ONNX Runtime: " + Utf8(Bind<GetMessage>(2)(status))); }
            finally { Bind<Release>(93)(status); }
        }

        internal OrtSession(string modelPath)
        {
            if (!File.Exists(modelPath)) throw new FileNotFoundException("找不到上色模型。", modelPath);
            IntPtr getApi = Marshal.ReadIntPtr(OrtGetApiBase());
            api = ((GetApi)Marshal.GetDelegateForFunctionPointer(getApi, typeof(GetApi)))(16);
            if (api == IntPtr.Zero) throw new NotSupportedException("请使用 ONNX Runtime 1.16 或更高版本。");
            IntPtr options = IntPtr.Zero;
            try
            {
                Check(Bind<CreateEnv>(3)(3, "Recolor", out env));
                Check(Bind<DisableTelemetry>(6)(env));
                Check(Bind<Create>(10)(out options));
                Check(Bind<SetOption>(24)(options, Math.Min(4, Environment.ProcessorCount)));
                Check(Bind<SetOption>(25)(options, 1));
                Check(Bind<CreateSession>(7)(env, Path.GetFullPath(modelPath), options, out session));

                UIntPtr inputs, outputs;
                Check(Bind<GetSize>(30)(session, out inputs));
                Check(Bind<GetSize>(31)(session, out outputs));
                if (inputs.ToUInt64() != 1 || outputs.ToUInt64() != 1)
                    throw new InvalidDataException("上色模型应只有一个输入和一个输出。");
                // The default allocator is borrowed. Its name buffers are ours to free.
                Check(Bind<Create>(78)(out allocator));
                Check(Bind<GetName>(36)(session, UIntPtr.Zero, allocator, out inputName));
                Check(Bind<GetName>(37)(session, UIntPtr.Zero, allocator, out outputName));
                InputName = Utf8(inputName);
                OutputName = Utf8(outputName);
                InputShape = ModelShape(33);
                OutputShape = ModelShape(34);
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                if (options != IntPtr.Zero) Bind<Release>(100)(options);
            }
        }

        private long[] ModelShape(int slot)
        {
            IntPtr type, tensorInfo;
            Check(Bind<GetTypeInfo>(slot)(session, UIntPtr.Zero, out type));
            try
            {
                // CastTypeInfoToTensorInfo returns a borrowed pointer valid while type is alive.
                Check(Bind<GetPointer>(55)(type, out tensorInfo));
                if (tensorInfo == IntPtr.Zero) throw new InvalidDataException("上色模型需要张量输入和输出。");
                return ReadShape(tensorInfo);
            }
            finally { Bind<Release>(98)(type); }
        }

        private long[] ReadShape(IntPtr info)
        {
            int elementType;
            UIntPtr rank;
            Check(Bind<GetElementType>(60)(info, out elementType));
            if (elementType != FloatType) throw new InvalidDataException("上色模型需要 float32 张量。");
            Check(Bind<GetSize>(61)(info, out rank));
            long[] dims = new long[checked((int)rank.ToUInt64())];
            if (dims.Length != 0) Check(Bind<GetDimensions>(62)(info, dims, rank));
            return dims;
        }

        private static int ElementCount(long[] dims)
        {
            int count = 1;
            foreach (long dim in dims)
            {
                if (dim < 1) throw new ArgumentException("张量各维度必须为正数。");
                count = checked(count * (int)dim);
            }
            return count;
        }

        internal float[] Run(float[] data, long[] dims, out long[] resultShape)
        {
            lock (sync)
            {
                if (session == IntPtr.Zero) throw new ObjectDisposedException("OrtSession");
                if (data == null || dims == null || dims.Length == 0 || ElementCount(dims) != data.Length)
                    throw new ArgumentException("输入数据长度与张量形状不符。");
                IntPtr input = IntPtr.Zero, output = IntPtr.Zero, info = IntPtr.Zero, buffer;
                try
                {
                    // Let ORT own both buffers so no managed image must stay pinned during inference.
                    Check(Bind<CreateTensor>(48)(allocator, dims, (UIntPtr)dims.Length, FloatType, out input));
                    Check(Bind<GetPointer>(51)(input, out buffer));
                    Marshal.Copy(data, 0, buffer, data.Length);
                    Check(Bind<Evaluate>(9)(session, IntPtr.Zero, ref inputName, ref input, (UIntPtr)1,
                        ref outputName, (UIntPtr)1, ref output));
                    Check(Bind<GetPointer>(65)(output, out info));
                    resultShape = ReadShape(info);
                    float[] result = new float[ElementCount(resultShape)];
                    Check(Bind<GetPointer>(51)(output, out buffer));
                    Marshal.Copy(buffer, result, 0, result.Length);
                    return result;
                }
                finally
                {
                    if (info != IntPtr.Zero) Bind<Release>(99)(info);
                    if (output != IntPtr.Zero) Bind<Release>(96)(output);
                    if (input != IntPtr.Zero) Bind<Release>(96)(input);
                }
            }
        }

        private void FreeName(ref IntPtr name)
        {
            if (name == IntPtr.Zero) return;
            IntPtr status = Bind<Free>(76)(allocator, name);
            name = IntPtr.Zero;
            if (status != IntPtr.Zero) Bind<Release>(93)(status);
        }

        private void Close()
        {
            FreeName(ref inputName);
            FreeName(ref outputName);
            if (session != IntPtr.Zero) Bind<Release>(95)(session);
            if (env != IntPtr.Zero) Bind<Release>(92)(env);
            session = env = IntPtr.Zero;
        }

        public void Dispose()
        {
            lock (sync) { Close(); }
            GC.SuppressFinalize(this);
        }

        ~OrtSession() { Close(); }
    }
}
