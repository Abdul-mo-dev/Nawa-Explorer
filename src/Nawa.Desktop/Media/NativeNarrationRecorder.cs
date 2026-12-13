using System.Runtime.InteropServices;
using Nawa.Documents;

namespace Nawa.Desktop.Media;

/// <summary>Windows event-driven PCM capture. No managed callback executes on a driver thread.</summary>
public sealed class NativeNarrationRecorder : IAsyncDisposable
{
    // A defective audio driver can retain a buffer after reset. Keep the event,
    // headers and object rooted until process exit rather than freeing live memory.
    private static readonly List<NativeNarrationRecorder> UnreleasedDevices = [];
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat { public ushort Tag, Channels; public uint SamplesPerSecond, AverageBytesPerSecond; public ushort BlockAlign, BitsPerSample, ExtraSize; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader { public IntPtr Data; public uint BufferLength, BytesRecorded; public UIntPtr User; public uint Flags, Loops; public IntPtr Next; public UIntPtr Reserved; }
    private sealed record Buffer(IntPtr Header, IntPtr Data) { public bool Prepared, Queued, Returned; }
    private readonly object nativeGate = new(), dataGate = new();
    private readonly AutoResetEvent ready = new(false);
    private readonly MemoryStream pcm = new();
    private readonly List<Buffer> buffers = [];
    private readonly byte[] transfer = new byte[8192];
    private IntPtr device;
    private Task? worker;
    private int state; // new, recording, paused, stopping, stopped, disposed
    private long stoppingAt;
    private bool retained;
    private float peak;
    public bool IsRecording => Volatile.Read(ref state) == 1;
    public bool IsPaused => Volatile.Read(ref state) == 2;
    public bool IsStopped => Volatile.Read(ref state) == 4;
    public double DurationMilliseconds { get { lock (dataGate) return pcm.Length * 1000d / NarrationAudio.BytesPerSecond; } }
    public float Peak => Volatile.Read(ref peak);
    public Exception? Error { get; private set; }
    public bool LimitReached { get; private set; }
    public static bool IsAvailable => OperatingSystem.IsWindows();
    public void Start()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native microphone narration is currently available on Windows. An existing narration audio file can be embedded on every supported desktop platform.");
        lock (nativeGate)
        {
            lock (UnreleasedDevices) if (UnreleasedDevices.Count != 0) throw new IOException("A previous microphone device did not release its buffers. Restart Nawa before recording another take.");
            if (state != 0) throw new InvalidOperationException("Start a new recorder for another take.");
            var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSecond = NarrationAudio.SampleRate, AverageBytesPerSecond = NarrationAudio.BytesPerSecond, BlockAlign = 2, BitsPerSample = 16 };
            Check(waveInOpen(out device, uint.MaxValue, ref format, ready.SafeWaitHandle.DangerousGetHandle(), UIntPtr.Zero, 0x00050000));
            try
            {
                for (var n = 0; n < 4; n++)
                {
                    var header = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHeader>()); IntPtr data;
                    try { data = Marshal.AllocHGlobal(transfer.Length); } catch { Marshal.FreeHGlobal(header); throw; }
                    var buffer = new Buffer(header, data); buffers.Add(buffer);
                    Marshal.StructureToPtr(new WaveHeader { Data = buffer.Data, BufferLength = (uint)transfer.Length }, buffer.Header, false);
                    Check(waveInPrepareHeader(device, buffer.Header, HeaderSize)); buffer.Prepared = true; Check(waveInAddBuffer(device, buffer.Header, HeaderSize)); buffer.Queued = true;
                }
                Volatile.Write(ref state, 1); worker = Task.Factory.StartNew(Consume, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default); Check(waveInStart(device));
            }
            catch { BeginStopping(); _ = waveInReset(device); ready.Set(); if (worker is null) { Cleanup(); Volatile.Write(ref state, 4); } throw; }
        }
    }
    public void Pause()
    {
        lock (nativeGate) { if (state != 1) return; Check(waveInStop(device)); Volatile.Write(ref state, 2); }
    }
    public void Resume()
    {
        lock (nativeGate) { if (state != 2) return; Check(waveInStart(device)); Volatile.Write(ref state, 1); }
    }
    public Task StopAsync()
    {
        lock (nativeGate)
        {
            if (state == 0) { Volatile.Write(ref state, 4); return Task.CompletedTask; }
            if (state is 1 or 2) { BeginStopping(); var result = waveInReset(device); if (result != 0) Error ??= new IOException("The microphone reset failed (" + result + ")."); ready.Set(); }
            return worker ?? Task.CompletedTask;
        }
    }
    private void Consume()
    {
        try
        {
            while (true)
            {
                ready.WaitOne(100);
                lock (nativeGate)
                {
                    foreach (var buffer in buffers.Where(b => b.Queued && !b.Returned))
                    {
                        var header = Marshal.PtrToStructure<WaveHeader>(buffer.Header); if ((header.Flags & 1) == 0) continue; buffer.Returned = true;
                        if (header.BytesRecorded > transfer.Length || header.BytesRecorded % 2 != 0) throw new InvalidDataException("The microphone returned an invalid PCM buffer length.");
                        if (header.BytesRecorded > 0)
                        {
                            Marshal.Copy(buffer.Data, transfer, 0, (int)header.BytesRecorded); var count = (int)header.BytesRecorded;
                            lock (dataGate) { count = (int)Math.Min(count, NarrationAudio.MaximumPcmBytes - pcm.Length); count -= count % 2; if (count > 0) pcm.Write(transfer, 0, count); LimitReached = pcm.Length >= NarrationAudio.MaximumPcmBytes - 1; }
                            var maximum = 0; for (var i = 0; i < count; i += 2) maximum = Math.Max(maximum, Math.Abs((int)System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(transfer.AsSpan(i)))); Volatile.Write(ref peak, maximum / 32768f);
                        }
                        if (LimitReached && (state is 1 or 2)) { BeginStopping(); Check(waveInReset(device)); }
                        if (state is 1 or 2) { header.BytesRecorded = 0; Marshal.StructureToPtr(header, buffer.Header, false); Check(waveInAddBuffer(device, buffer.Header, HeaderSize)); buffer.Returned = false; }
                    }
                    if (state >= 3 && buffers.All(b => !b.Queued || b.Returned)) break;
                    if (state >= 3 && Environment.TickCount64 - stoppingAt > 5000) { Error ??= new IOException("The microphone did not return its buffers within five seconds."); break; }
                }
            }
        }
        catch (Exception error) { Error ??= error; lock (nativeGate) { BeginStopping(); if (device != IntPtr.Zero) _ = waveInReset(device); } }
        finally { lock (nativeGate) { Cleanup(); Volatile.Write(ref peak, 0); if (state != 5) Volatile.Write(ref state, 4); } }
    }
    private void BeginStopping() { if (state < 3) { stoppingAt = Environment.TickCount64; Volatile.Write(ref state, 3); } }
    private void Cleanup()
    {
        // Reset returns queued buffers before unprepare/free. If a driver refuses
        // unprepare, retain its still-owned memory rather than freeing live buffers.
        foreach (var buffer in buffers.ToArray())
        {
            if (buffer.Prepared && device != IntPtr.Zero && waveInUnprepareHeader(device, buffer.Header, HeaderSize) != 0) { Error ??= new IOException("A microphone buffer could not be released by the device."); continue; }
            Marshal.FreeHGlobal(buffer.Data); Marshal.FreeHGlobal(buffer.Header); buffers.Remove(buffer);
        }
        if (device != IntPtr.Zero) { var result = waveInClose(device); if (result == 0) device = IntPtr.Zero; else Error ??= new IOException("The microphone device could not be closed (" + result + ")."); }
        if (device != IntPtr.Zero && !retained) { lock (UnreleasedDevices) UnreleasedDevices.Add(this); retained = true; }
    }
    public byte[] GetWave()
    {
        if (!IsStopped) throw new InvalidOperationException("Stop the recording before inserting it."); if (Error is not null) throw new IOException("The narration recording did not complete.", Error);
        lock (dataGate) return NarrationAudio.FromPcm(pcm.GetBuffer().AsSpan(0, (int)pcm.Length));
    }
    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref state) == 5) return; await StopAsync(); lock (nativeGate) { if (!retained) Cleanup(); Volatile.Write(ref state, 5); }
        // An unreleased device still owns its event handle. Keeping that handle is
        // preferable to a driver writing into a newly recycled OS handle.
        if (device == IntPtr.Zero) ready.Dispose(); lock (dataGate) pcm.Dispose();
    }
    private static uint HeaderSize => (uint)Marshal.SizeOf<WaveHeader>();
    private static void Check(uint result) { if (result != 0) throw new IOException("Microphone capture failed (Windows multimedia error " + result + "). Check the selected default recording device and microphone access in Windows Settings."); }
    [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr input, uint deviceId, ref WaveFormat format, IntPtr callbackEvent, UIntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr input, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr input, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr input, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr input);
    [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr input);
    [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr input);
    [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr input);
}
