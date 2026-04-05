using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace HybridLoopbackWhisper
{
    internal static class Program
    {
        private static readonly BlockingCollection<AudioSegment> SegmentQueue = new BlockingCollection<AudioSegment>(new ConcurrentQueue<AudioSegment>());
        private static readonly ManualResetEvent StopEvent = new ManualResetEvent(false);

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            AppConfig config;
            string parseError;
            if (!AppConfig.TryParse(args, out config, out parseError))
            {
                Console.WriteLine(parseError);
                AppConfig.PrintUsage();
                return 1;
            }

            if (!File.Exists(config.WhisperExecutable))
            {
                Console.WriteLine("Executável do whisper não encontrado: " + config.WhisperExecutable);
                return 1;
            }

            if (!File.Exists(config.ModelPath))
            {
                Console.WriteLine("Modelo do whisper não encontrado: " + config.ModelPath);
                return 1;
            }

            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs eventArgs)
            {
                eventArgs.Cancel = true;
                StopEvent.Set();
            };

            Thread transcriber = new Thread(delegate() { TranscriptionLoop(config); });
            transcriber.IsBackground = true;
            transcriber.Start();

            try
            {
                CaptureLoop(config);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Falha na captura: " + ex.Message);
                StopEvent.Set();
            }
            finally
            {
                SegmentQueue.CompleteAdding();
                transcriber.Join();
            }

            return 0;
        }

        private static void CaptureLoop(AppConfig config)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient audioClient = null;
            IAudioCaptureClient captureClient = null;
            IntPtr waveFormatPtr = IntPtr.Zero;

            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device));

                string endpointId;
                Marshal.ThrowExceptionForHR(device.GetId(out endpointId));

                Guid audioClientGuid = typeof(IAudioClient).GUID;
                object audioClientObject;
                Marshal.ThrowExceptionForHR(device.Activate(ref audioClientGuid, CLSCTX.CLSCTX_ALL, IntPtr.Zero, out audioClientObject));
                audioClient = (IAudioClient)audioClientObject;

                Marshal.ThrowExceptionForHR(audioClient.GetMixFormat(out waveFormatPtr));
                WaveFormatDescription mixFormat = WaveFormatDescription.FromPointer(waveFormatPtr);

                long requestedDuration = 10000000;
                int streamFlags = AudioClientStreamFlags.Loopback;
                Guid sessionGuid = Guid.Empty;

                Marshal.ThrowExceptionForHR(audioClient.Initialize(
                    AUDCLNT_SHAREMODE.SHARED,
                    streamFlags,
                    requestedDuration,
                    0,
                    waveFormatPtr,
                    ref sessionGuid));

                uint bufferFrameCount;
                Marshal.ThrowExceptionForHR(audioClient.GetBufferSize(out bufferFrameCount));

                Guid captureClientGuid = typeof(IAudioCaptureClient).GUID;
                object captureClientObject;
                Marshal.ThrowExceptionForHR(audioClient.GetService(ref captureClientGuid, out captureClientObject));
                captureClient = (IAudioCaptureClient)captureClientObject;

                Console.WriteLine("Capturando loopback do dispositivo padrão do Windows");
                Console.WriteLine("Endpoint ID: " + endpointId);
                Console.WriteLine("Formato mix: " + mixFormat.ToDisplayString());
                Console.WriteLine("Janela de transcrição: " + config.SegmentSeconds.ToString(CultureInfo.InvariantCulture) + "s");
                Console.WriteLine("Target para whisper.cpp: mono " + config.TargetSampleRate + " Hz");
                Console.WriteLine();
                Console.WriteLine("Pressione Ctrl+C para parar.");
                Console.WriteLine();

                Marshal.ThrowExceptionForHR(audioClient.Start());

                int bytesPerFrame = mixFormat.BlockAlign;
                int framesPerSegment = Math.Max(1, mixFormat.SampleRate * config.SegmentSeconds);
                List<byte> rawSegment = new List<byte>(framesPerSegment * bytesPerFrame);
                int accumulatedFrames = 0;

                while (!StopEvent.WaitOne(10))
                {
                    uint nextPacketSize;
                    Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out nextPacketSize));

                    while (nextPacketSize > 0)
                    {
                        IntPtr packetData;
                        uint framesAvailable;
                        AudioClientBufferFlags flags;
                        ulong devicePosition;
                        ulong qpcPosition;

                        Marshal.ThrowExceptionForHR(captureClient.GetBuffer(
                            out packetData,
                            out framesAvailable,
                            out flags,
                            out devicePosition,
                            out qpcPosition));

                        try
                        {
                            int packetBytes = (int)framesAvailable * bytesPerFrame;
                            byte[] managedBuffer = new byte[packetBytes];

                            if ((flags & AudioClientBufferFlags.Silent) != 0 || packetData == IntPtr.Zero)
                            {
                                Array.Clear(managedBuffer, 0, managedBuffer.Length);
                            }
                            else
                            {
                                Marshal.Copy(packetData, managedBuffer, 0, packetBytes);
                            }

                            rawSegment.AddRange(managedBuffer);
                            accumulatedFrames += (int)framesAvailable;

                            if (accumulatedFrames >= framesPerSegment)
                            {
                                SegmentQueue.Add(new AudioSegment(rawSegment.ToArray(), mixFormat, DateTime.Now), CancellationToken.None);
                                rawSegment.Clear();
                                accumulatedFrames = 0;
                            }
                        }
                        finally
                        {
                            Marshal.ThrowExceptionForHR(captureClient.ReleaseBuffer(framesAvailable));
                        }

                        Marshal.ThrowExceptionForHR(captureClient.GetNextPacketSize(out nextPacketSize));
                    }
                }
            }
            finally
            {
                if (audioClient != null)
                {
                    try
                    {
                        audioClient.Stop();
                    }
                    catch
                    {
                    }
                }

                if (waveFormatPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(waveFormatPtr);
                }

                if (captureClient != null)
                {
                    Marshal.ReleaseComObject(captureClient);
                }

                if (audioClient != null)
                {
                    Marshal.ReleaseComObject(audioClient);
                }

                if (device != null)
                {
                    Marshal.ReleaseComObject(device);
                }

                if (enumerator != null)
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }
        }

        private static void TranscriptionLoop(AppConfig config)
        {
            foreach (AudioSegment segment in SegmentQueue.GetConsumingEnumerable())
            {
                try
                {
                    float rms;
                    short[] monoPcm16 = AudioConverter.ConvertToMono16k(segment.RawData, segment.Format, config.TargetSampleRate, out rms);

                    if (monoPcm16.Length == 0)
                    {
                        continue;
                    }

                    string tempFile = Path.Combine(Path.GetTempPath(), "loopback-" + Guid.NewGuid().ToString("N") + ".wav");
                    try
                    {
                        WavWriter.WriteMono16BitPcm(tempFile, monoPcm16, config.TargetSampleRate);
                        string transcript = WhisperRunner.Run(config, tempFile);
                        if (!string.IsNullOrWhiteSpace(transcript))
                        {
                            Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + transcript.Trim());
                        }
                    }
                    finally
                    {
                        if (!config.KeepTemporaryFiles && File.Exists(tempFile))
                        {
                            File.Delete(tempFile);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Erro na transcrição: " + ex.Message);
                }
            }
        }
    }

    internal sealed class AppConfig
    {
        public string WhisperExecutable;
        public string ModelPath;
        public string Language;
        public int SegmentSeconds;
        public int TargetSampleRate;
        public string WhisperArgsTemplate;
        public bool KeepTemporaryFiles;

        public static bool TryParse(string[] args, out AppConfig config, out string error)
        {
            config = new AppConfig();
            config.WhisperExecutable = GetSetting(args, "--whisper-exe", "WHISPER_CPP_EXE");
            config.ModelPath = GetSetting(args, "--model", "WHISPER_MODEL");
            config.Language = GetSetting(args, "--language", "WHISPER_LANGUAGE");
            config.WhisperArgsTemplate = GetSetting(args, "--args-template", "WHISPER_ARGS_TEMPLATE");

            if (string.IsNullOrWhiteSpace(config.Language))
            {
                config.Language = "pt";
            }

            if (string.IsNullOrWhiteSpace(config.WhisperArgsTemplate))
            {
                config.WhisperArgsTemplate = "-m \"{model}\" -f \"{input}\" -l {language} -mc 256 -sow -np -nt";
            }

            config.SegmentSeconds = ParseInt(GetSetting(args, "--segment-seconds", "WHISPER_SEGMENT_SECONDS"), 3);
            config.TargetSampleRate = ParseInt(GetSetting(args, "--target-rate", "WHISPER_TARGET_RATE"), 16000);
            config.KeepTemporaryFiles = HasFlag(args, "--keep-temp");

            if (string.IsNullOrWhiteSpace(config.WhisperExecutable))
            {
                error = "Informe --whisper-exe ou defina WHISPER_CPP_EXE.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(config.ModelPath))
            {
                error = "Informe --model ou defina WHISPER_MODEL.";
                return false;
            }

            error = null;
            return true;
        }

        public static void PrintUsage()
        {
            Console.WriteLine("Uso:");
            Console.WriteLine("  HybridLoopbackWhisper.exe --whisper-exe C:\\tools\\whisper-cli.exe --model C:\\models\\ggml-base.bin");
            Console.WriteLine();
            Console.WriteLine("Parâmetros opcionais:");
            Console.WriteLine("  --language pt");
            Console.WriteLine("  --segment-seconds 3");
            Console.WriteLine("  --target-rate 16000");
            Console.WriteLine("  --args-template \"-m \\\"{model}\\\" -f \\\"{input}\\\" -l {language} -mc 256 -sow -np -nt\"");
            Console.WriteLine("  --keep-temp");
        }

        private static string GetSetting(string[] args, string argName, string envName)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], argName, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length)
                    {
                        return null;
                    }

                    return args[i + 1];
                }
            }

            return Environment.GetEnvironmentVariable(envName);
        }

        private static bool HasFlag(string[] args, string argName)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], argName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static int ParseInt(string value, int fallback)
        {
            int parsed;
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0)
            {
                return parsed;
            }

            return fallback;
        }
    }

    internal sealed class AudioSegment
    {
        public readonly byte[] RawData;
        public readonly WaveFormatDescription Format;
        public readonly DateTime Timestamp;

        public AudioSegment(byte[] rawData, WaveFormatDescription format, DateTime timestamp)
        {
            RawData = rawData;
            Format = format;
            Timestamp = timestamp;
        }
    }

    internal static class WhisperRunner
    {
        public static string Run(AppConfig config, string inputFile)
        {
            string arguments = config.WhisperArgsTemplate
                .Replace("{model}", config.ModelPath)
                .Replace("{input}", inputFile)
                .Replace("{language}", config.Language);

            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = config.WhisperExecutable;
            startInfo.Arguments = arguments;
            startInfo.UseShellExecute = false;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            startInfo.StandardOutputEncoding = Encoding.UTF8;
            startInfo.StandardErrorEncoding = Encoding.UTF8;
            startInfo.CreateNoWindow = true;

            using (Process process = Process.Start(startInfo))
            {
                string stdout = process.StandardOutput.ReadToEnd();
                string stderr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException("whisper.cpp retornou código " + process.ExitCode + ": " + stderr.Trim());
                }

                return NormalizeWhisperOutput(stdout, stderr);
            }
        }

        private static string NormalizeWhisperOutput(string stdout, string stderr)
        {
            StringBuilder builder = new StringBuilder();
            string[] lines = (stdout ?? string.Empty).Replace("\r", string.Empty).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line.StartsWith("whisper_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (line.StartsWith("system_info", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.AppendLine();
                }

                builder.Append(line);
            }

            if (builder.Length == 0 && !string.IsNullOrWhiteSpace(stderr))
            {
                return stderr.Trim();
            }

            return builder.ToString().Trim();
        }
    }

    internal static class AudioConverter
    {
        public static short[] ConvertToMono16k(byte[] rawData, WaveFormatDescription inputFormat, int targetRate, out float rms)
        {
            float[] mono = DecodeToMono(rawData, inputFormat);
            rms = ComputeRms(mono);

            if (mono.Length == 0)
            {
                return new short[0];
            }

            float[] resampled = Resample(mono, inputFormat.SampleRate, targetRate);
            short[] pcm16 = new short[resampled.Length];

            for (int i = 0; i < resampled.Length; i++)
            {
                float sample = resampled[i];
                if (sample > 1.0f)
                {
                    sample = 1.0f;
                }
                else if (sample < -1.0f)
                {
                    sample = -1.0f;
                }

                pcm16[i] = (short)Math.Round(sample * 32767.0f);
            }

            return pcm16;
        }

        private static float[] DecodeToMono(byte[] rawData, WaveFormatDescription inputFormat)
        {
            if (rawData == null || rawData.Length == 0)
            {
                return new float[0];
            }

            int bytesPerSample = inputFormat.BitsPerSample / 8;
            if (bytesPerSample <= 0 || inputFormat.Channels <= 0)
            {
                return new float[0];
            }

            int frameCount = rawData.Length / inputFormat.BlockAlign;
            float[] mono = new float[frameCount];

            for (int frame = 0; frame < frameCount; frame++)
            {
                float sum = 0.0f;
                int frameOffset = frame * inputFormat.BlockAlign;

                for (int channel = 0; channel < inputFormat.Channels; channel++)
                {
                    int sampleOffset = frameOffset + (channel * bytesPerSample);
                    sum += DecodeSample(rawData, sampleOffset, inputFormat);
                }

                mono[frame] = sum / inputFormat.Channels;
            }

            return mono;
        }

        private static float DecodeSample(byte[] rawData, int offset, WaveFormatDescription inputFormat)
        {
            if (inputFormat.IsFloat && inputFormat.BitsPerSample == 32)
            {
                return BitConverter.ToSingle(rawData, offset);
            }

            if (inputFormat.BitsPerSample == 16)
            {
                return BitConverter.ToInt16(rawData, offset) / 32768.0f;
            }

            if (inputFormat.BitsPerSample == 24)
            {
                int value = rawData[offset] | (rawData[offset + 1] << 8) | (rawData[offset + 2] << 16);
                if ((value & 0x800000) != 0)
                {
                    value |= unchecked((int)0xFF000000);
                }

                return value / 8388608.0f;
            }

            if (inputFormat.BitsPerSample == 32)
            {
                return BitConverter.ToInt32(rawData, offset) / 2147483648.0f;
            }

            throw new NotSupportedException("Formato de áudio não suportado: " + inputFormat.ToDisplayString());
        }

        private static float ComputeRms(float[] samples)
        {
            if (samples.Length == 0)
            {
                return 0.0f;
            }

            double sum = 0.0;
            for (int i = 0; i < samples.Length; i++)
            {
                sum += samples[i] * samples[i];
            }

            return (float)(Math.Sqrt(sum / samples.Length) * 32768.0);
        }

        private static float[] Resample(float[] input, int sourceRate, int targetRate)
        {
            if (input.Length == 0 || sourceRate == targetRate)
            {
                return input;
            }

            int outputLength = Math.Max(1, (int)Math.Round((double)input.Length * targetRate / sourceRate));
            float[] output = new float[outputLength];

            for (int i = 0; i < outputLength; i++)
            {
                double sourcePosition = (double)i * (input.Length - 1) / Math.Max(1, outputLength - 1);
                int index = (int)sourcePosition;
                int nextIndex = Math.Min(index + 1, input.Length - 1);
                double fraction = sourcePosition - index;
                output[i] = (float)(input[index] + ((input[nextIndex] - input[index]) * fraction));
            }

            return output;
        }
    }

    internal static class WavWriter
    {
        public static void WriteMono16BitPcm(string path, short[] samples, int sampleRate)
        {
            using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                int dataLength = samples.Length * sizeof(short);

                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataLength);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(sampleRate);
                writer.Write(sampleRate * sizeof(short));
                writer.Write((short)sizeof(short));
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataLength);

                for (int i = 0; i < samples.Length; i++)
                {
                    writer.Write(samples[i]);
                }
            }
        }
    }

    internal sealed class WaveFormatDescription
    {
        private static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new Guid("00000001-0000-0010-8000-00aa00389b71");
        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00aa00389b71");

        public int SampleRate;
        public int Channels;
        public int BitsPerSample;
        public int BlockAlign;
        public bool IsFloat;

        public static WaveFormatDescription FromPointer(IntPtr pointer)
        {
            WAVEFORMATEX baseFormat = (WAVEFORMATEX)Marshal.PtrToStructure(pointer, typeof(WAVEFORMATEX));
            WaveFormatDescription description = new WaveFormatDescription();
            description.SampleRate = (int)baseFormat.nSamplesPerSec;
            description.Channels = baseFormat.nChannels;
            description.BitsPerSample = baseFormat.wBitsPerSample;
            description.BlockAlign = baseFormat.nBlockAlign;
            description.IsFloat = baseFormat.wFormatTag == WaveFormatTags.IeeeFloat;

            if (baseFormat.wFormatTag == WaveFormatTags.Extensible)
            {
                WAVEFORMATEXTENSIBLE extensible = (WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(pointer, typeof(WAVEFORMATEXTENSIBLE));
                if (extensible.SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT)
                {
                    description.IsFloat = true;
                }
                else if (extensible.SubFormat == KSDATAFORMAT_SUBTYPE_PCM)
                {
                    description.IsFloat = false;
                }

                description.BitsPerSample = extensible.Format.wBitsPerSample;
                description.BlockAlign = extensible.Format.nBlockAlign;
                description.Channels = extensible.Format.nChannels;
                description.SampleRate = (int)extensible.Format.nSamplesPerSec;
            }

            return description;
        }

        public string ToDisplayString()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} canais, {1} Hz, {2} bits, {3}",
                Channels,
                SampleRate,
                BitsPerSample,
                IsFloat ? "float" : "pcm");
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public short nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public short nBlockAlign;
        public short wBitsPerSample;
        public short cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public short wValidBitsPerSample;
        public int dwChannelMask;
        public Guid SubFormat;
    }

    internal static class WaveFormatTags
    {
        public const ushort Pcm = 0x0001;
        public const ushort IeeeFloat = 0x0003;
        public const ushort Extensible = 0xFFFE;
    }

    [Flags]
    internal enum AudioClientBufferFlags : uint
    {
        None = 0,
        DataDiscontinuity = 0x1,
        Silent = 0x2,
        TimestampError = 0x4
    }

    internal static class AudioClientStreamFlags
    {
        public const int Loopback = 0x00020000;
    }

    internal enum AUDCLNT_SHAREMODE
    {
        SHARED = 0,
        EXCLUSIVE = 1
    }

    internal enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    internal enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    [Flags]
    internal enum CLSCTX : uint
    {
        CLSCTX_INPROC_SERVER = 0x1,
        CLSCTX_INPROC_HANDLER = 0x2,
        CLSCTX_LOCAL_SERVER = 0x4,
        CLSCTX_REMOTE_SERVER = 0x10,
        CLSCTX_ALL = CLSCTX_INPROC_SERVER | CLSCTX_INPROC_HANDLER | CLSCTX_LOCAL_SERVER | CLSCTX_REMOTE_SERVER
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out object devices);
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        int RegisterEndpointNotificationCallback(IntPtr client);
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        int Activate(ref Guid iid, CLSCTX clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
        int OpenPropertyStore(int storageAccessMode, out IntPtr properties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetState(out int state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        int Initialize(
            AUDCLNT_SHAREMODE shareMode,
            int streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr format,
            ref Guid audioSessionGuid);

        int GetBufferSize(out uint bufferSize);
        int GetStreamLatency(out long latency);
        int GetCurrentPadding(out uint currentPadding);
        int IsFormatSupported(AUDCLNT_SHAREMODE shareMode, IntPtr format, IntPtr closestMatchFormat);
        int GetMixFormat(out IntPtr deviceFormatPointer);
        int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService(ref Guid serviceGuid, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        int GetBuffer(
            out IntPtr data,
            out uint numFramesToRead,
            out AudioClientBufferFlags flags,
            out ulong devicePosition,
            out ulong qpcPosition);

        int ReleaseBuffer(uint numFramesRead);
        int GetNextPacketSize(out uint numFramesInNextPacket);
    }
}








