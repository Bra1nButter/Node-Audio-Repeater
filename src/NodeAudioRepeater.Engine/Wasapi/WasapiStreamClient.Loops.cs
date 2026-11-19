using System;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Interop;

namespace NodeAudioRepeater.Engine.Wasapi;

public sealed partial class WasapiStreamClient
{
    private void RunCaptureLoop()
    {
        IntPtr mmcssHandle = IntPtr.Zero;
        if (_config.EnableMmcss)
        {
            int taskIndex = 0;
            mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvSetMmThreadPriority(mmcssHandle, AvrtPriority.Critical);
            }
        }

        try
        {
            var audioClient = _audioClient;
            if (audioClient == null) return;
            var captureClient = audioClient.AudioCaptureClient;
            audioClient.Start();
            int packetsSeen = 0;

            while (_isRunning)
            {
                int waitResult;
                try
                {
                    waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (waitResult == 1) break;
                if (waitResult == WaitHandle.WaitTimeout) continue;

                int packetsInWake = 0;

                while (_isRunning)
                {
                    int packetSize = captureClient.GetNextPacketSize();
                    if (packetSize <= 0) break;

                    IntPtr pData = captureClient.GetBuffer(
                        out int numFramesRead,
                        out AudioClientBufferFlags bufferFlags,
                        out _,
                        out _);

                    if (numFramesRead == 0) break;

                    try
                    {
                        packetsSeen++;
                        packetsInWake++;

                        if (packetsSeen > 8 && (bufferFlags & AudioClientBufferFlags.DataDiscontinuity) != 0)
                        {
                            Interlocked.Increment(ref _hardwareDiscontinuityCount);
                        }

                        bool isSilent = (bufferFlags & AudioClientBufferFlags.Silent) != 0;
                        int hwChannels = _hardwareFormat.Channels;
                        int targetChannels = _streamFormat.Channels;
                        int hwFloats = numFramesRead * hwChannels;

                        if (_conversionBuffer == null || _conversionBuffer.Length < hwFloats)
                        {
                            _conversionBuffer = new float[hwFloats * 2];
                        }
                        Span<float> hwSpan = _conversionBuffer.AsSpan(0, hwFloats);

                        if (isSilent)
                        {
                            hwSpan.Clear();
                        }
                        else
                        {
                            BufferConverter.ConvertToFloat32(
                                pData,
                                hwSpan,
                                numFramesRead,
                                hwChannels,
                                _hardwareFormat.BitDepth,
                                _hardwareFormat.Encoding);
                        }

                        Span<float> streamSpan;
                        if (hwChannels == targetChannels)
                        {
                            streamSpan = hwSpan;
                        }
                        else
                        {
                            int targetFloats = numFramesRead * targetChannels;
                            if (_channelAdaptBuffer == null || _channelAdaptBuffer.Length < targetFloats)
                            {
                                _channelAdaptBuffer = new float[targetFloats * 2];
                            }
                            Span<float> outSpan = _channelAdaptBuffer.AsSpan(0, targetFloats);
                            AdaptChannels(hwSpan, outSpan, numFramesRead, hwChannels, targetChannels);
                            streamSpan = outSpan;
                        }

                        if (_hwRateAdapter == null)
                        {
                            _callback?.Invoke(streamSpan, numFramesRead, targetChannels);
                        }
                        else
                        {
                            int expectedOut = Math.Max(1, (int)Math.Ceiling(numFramesRead * ((double)_streamFormat.SampleRate / _hardwareFormat.SampleRate)) + 16);
                            int outFloats = expectedOut * targetChannels;
                            if (_rateAdaptBuffer == null || _rateAdaptBuffer.Length < outFloats)
                            {
                                _rateAdaptBuffer = new float[outFloats * 2];
                            }
                            Span<float> resampled = _rateAdaptBuffer.AsSpan(0, outFloats);
                            _hwRateAdapter.ProcessInterleaved(streamSpan, resampled, out _, out int produced);
                            if (produced > 0)
                            {
                                _callback?.Invoke(resampled.Slice(0, produced * targetChannels), produced, targetChannels);
                            }
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFramesRead);
                    }
                }

                // Severe OS capture stall (>= 3 packets queued in a single wakeup after warmup)
                if (packetsSeen > 12 && packetsInWake >= 3)
                {
                    Interlocked.Increment(ref _hardwareDiscontinuityCount);
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (COMException ex) when (WasapiAudioClient.IsDeviceInvalidated(ex.HResult))
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            DeviceInvalidated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            StreamErrorOccurred?.Invoke(this, ex);
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
            }
        }
    }

    private void RunRenderLoop()
    {
        IntPtr mmcssHandle = IntPtr.Zero;
        if (_config.EnableMmcss)
        {
            int taskIndex = 0;
            mmcssHandle = NativeMethods.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvSetMmThreadPriority(mmcssHandle, AvrtPriority.Critical);
            }
        }

        try
        {
            var audioClient = _audioClient;
            if (audioClient == null) return;
            var renderClient = audioClient.AudioRenderClient;
            int totalBufferFrames = audioClient.BufferSize;
            int periodFrames = Math.Max(16, audioClient.ActualPeriodFrames);
            int hwChannels = _hardwareFormat.Channels;
            int streamChannels = _streamFormat.Channels;
            bool isExclusive = audioClient.IsExclusive;
            int renderTicks = 0;

            int prefillFrames = totalBufferFrames;
            if (prefillFrames > 0)
            {
                IntPtr initialBuffer = renderClient.GetBuffer(prefillFrames);
                if (initialBuffer != IntPtr.Zero)
                {
                    unsafe
                    {
                        int byteCount = prefillFrames * _hardwareFormat.BytesPerFrame;
                        new Span<byte>((void*)initialBuffer, byteCount).Clear();
                    }
                }
                renderClient.ReleaseBuffer(prefillFrames, AudioClientBufferFlags.Silent);
            }

            audioClient.Start();

            while (_isRunning)
            {
                int waitResult;
                try
                {
                    waitResult = WaitHandle.WaitAny(_waitHandles, 500);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (waitResult == 1) break;
                if (waitResult == WaitHandle.WaitTimeout) continue;

                int framesToWrite;
                if (isExclusive)
                {
                    framesToWrite = totalBufferFrames;
                }
                else
                {
                    int padding = audioClient.CurrentPadding;
                    framesToWrite = totalBufferFrames - padding;

                    // Detect both complete hardware buffer starvation (padding == 0)
                    // and severe late wakeups (render thread missed >= 0.5 period) after warmup.
                    if (renderTicks > 10 && totalBufferFrames > periodFrames)
                    {
                        bool fullyStarved = padding == 0;
                        bool severelyLate = totalBufferFrames >= periodFrames * 2 &&
                                            framesToWrite > periodFrames + Math.Max(periodFrames / 2, 64);
                        if (fullyStarved || severelyLate)
                        {
                            Interlocked.Increment(ref _hardwareDiscontinuityCount);
                        }
                    }
                }

                if (framesToWrite <= 0) continue;
                renderTicks++;

                IntPtr pDst = renderClient.GetBuffer(framesToWrite);
                AudioClientBufferFlags flags = AudioClientBufferFlags.None;

                try
                {
                    int streamFloats = framesToWrite * streamChannels;
                    if (_conversionBuffer == null || _conversionBuffer.Length < streamFloats)
                    {
                        _conversionBuffer = new float[streamFloats * 2];
                    }
                    Span<float> streamSpan = _conversionBuffer.AsSpan(0, streamFloats);
                    streamSpan.Clear();

                    if (_hwRateAdapter == null)
                    {
                        _callback?.Invoke(streamSpan, framesToWrite, streamChannels);
                    }
                    else
                    {
                        double exactStreamFrames = framesToWrite * ((double)_streamFormat.SampleRate / _hardwareFormat.SampleRate) + _renderRateRemainder;
                        int streamFramesToPull = Math.Max(1, (int)Math.Round(exactStreamFrames));
                        _renderRateRemainder = Math.Clamp(exactStreamFrames - streamFramesToPull, -1.0, 1.0);

                        int pullFloats = streamFramesToPull * streamChannels;
                        if (_rateAdaptBuffer == null || _rateAdaptBuffer.Length < pullFloats)
                        {
                            _rateAdaptBuffer = new float[pullFloats * 2];
                        }
                        Span<float> pullSpan = _rateAdaptBuffer.AsSpan(0, pullFloats);
                        pullSpan.Clear();
                        _callback?.Invoke(pullSpan, streamFramesToPull, streamChannels);

                        _hwRateAdapter.ProcessInterleaved(pullSpan, streamSpan, out _, out int produced);
                        if (produced < framesToWrite)
                        {
                            streamSpan.Slice(produced * streamChannels).Clear();
                        }
                    }

                    if (streamChannels == hwChannels)
                    {
                        BufferConverter.ConvertFromFloat32(
                            streamSpan,
                            pDst,
                            framesToWrite,
                            hwChannels,
                            _hardwareFormat.BitDepth,
                            _hardwareFormat.Encoding);
                    }
                    else
                    {
                        int hwFloats = framesToWrite * hwChannels;
                        if (_channelAdaptBuffer == null || _channelAdaptBuffer.Length < hwFloats)
                        {
                            _channelAdaptBuffer = new float[hwFloats * 2];
                        }
                        Span<float> hwSpan = _channelAdaptBuffer.AsSpan(0, hwFloats);
                        AdaptChannels(streamSpan, hwSpan, framesToWrite, streamChannels, hwChannels);

                        BufferConverter.ConvertFromFloat32(
                            hwSpan,
                            pDst,
                            framesToWrite,
                            hwChannels,
                            _hardwareFormat.BitDepth,
                            _hardwareFormat.Encoding);
                    }
                }
                catch
                {
                    flags = AudioClientBufferFlags.Silent;
                    throw;
                }
                finally
                {
                    renderClient.ReleaseBuffer(framesToWrite, flags);
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (COMException ex) when (WasapiAudioClient.IsDeviceInvalidated(ex.HResult))
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            DeviceInvalidated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            lock (_lifecycleLock)
            {
                _isRunning = false;
                TeardownAudioClientUnderLock();
                _timerScope?.Dispose();
                _timerScope = null;
            }
            StreamErrorOccurred?.Invoke(this, ex);
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                NativeMethods.AvRevertMmThreadCharacteristics(mmcssHandle);
            }
        }
    }

    private static void AdaptChannels(ReadOnlySpan<float> src, Span<float> dst, int frames, int inCh, int outCh)
    {
        if (inCh == 1 && outCh >= 2)
        {
            for (int f = 0; f < frames; f++)
            {
                float mono = src[f];
                int baseOut = f * outCh;
                dst[baseOut] = mono;
                dst[baseOut + 1] = mono;
                for (int c = 2; c < outCh; c++) dst[baseOut + c] = 0f;
            }
            return;
        }

        if (inCh >= 2 && outCh == 1)
        {
            for (int f = 0; f < frames; f++)
            {
                int baseIn = f * inCh;
                dst[f] = 0.5f * (src[baseIn] + src[baseIn + 1]);
            }
            return;
        }

        int minCh = Math.Min(inCh, outCh);
        for (int f = 0; f < frames; f++)
        {
            int baseIn = f * inCh;
            int baseOut = f * outCh;
            for (int c = 0; c < minCh; c++)
            {
                dst[baseOut + c] = src[baseIn + c];
            }
            for (int c = minCh; c < outCh; c++)
            {
                dst[baseOut + c] = 0f;
            }
        }
    }

    private static WaveFormat ConvertToWaveFormat(AudioFormat format, bool exclusiveMode)
    {
        if (!exclusiveMode || format.IsFloat)
        {
            return WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
        }

        if (format.BitDepth == 24 || format.Channels > 2)
        {
            return new WaveFormatExtensible(format.SampleRate, format.BitDepth, format.Channels);
        }

        return new WaveFormat(format.SampleRate, format.BitDepth, format.Channels);
    }
}