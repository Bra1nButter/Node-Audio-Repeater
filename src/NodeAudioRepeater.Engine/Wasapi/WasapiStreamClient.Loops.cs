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

                        if (hwChannels == targetChannels)
                        {
                            _callback?.Invoke(hwSpan, numFramesRead, targetChannels);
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
                            _callback?.Invoke(outSpan, numFramesRead, targetChannels);
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFramesRead);
                    }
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
            int hwChannels = _hardwareFormat.Channels;
            int streamChannels = _streamFormat.Channels;
            bool isExclusive = audioClient.IsExclusive;

            // Prefill the complete WASAPI endpoint buffer on startup in BOTH Exclusive and Shared modes.
            // Prevents a large first-callback burst in Shared Mode (totalBufferFrames - padding)
            // that would otherwise drain the capture ring buffer dry at buffer sizes <= 512.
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
                }

                if (framesToWrite <= 0) continue;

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

                    _callback?.Invoke(streamSpan, framesToWrite, streamChannels);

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