using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Graph;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Graph;
using NodeAudioRepeater.Engine.Graph.Steps;
using Xunit;

namespace NodeAudioRepeater.Tests.Engine;

public sealed class MultiOutputClockAndMixedRateTests
{
    private sealed class EventClockEndpoint
    {
        public string NodeId { get; }
        public bool IsCapture { get; }
        public int PacketFrames { get; }
        public int Channels { get; }
        public double EffectiveRateHz { get; }
        public double SignalFreqHz { get; }
        public double NextTimeSec { get; set; }
        public double SinePhase { get; set; }

        public EventClockEndpoint(
            string nodeId,
            bool isCapture,
            int packetFrames,
            int channels,
            double effectiveRateHz,
            double initialPhaseOffsetSec,
            double signalFreqHz = 0.0)
        {
            NodeId = nodeId;
            IsCapture = isCapture;
            PacketFrames = packetFrames;
            Channels = channels;
            EffectiveRateHz = effectiveRateHz;
            NextTimeSec = initialPhaseOffsetSec + (packetFrames / effectiveRateHz);
            SignalFreqHz = signalFreqHz;
        }

        public void Advance() => NextTimeSec += PacketFrames / EffectiveRateHz;
    }

    private static AudioRoutingGraphModel BuildUserVacMultiRateGraph(bool muteSpeakers)
    {
        var graph = new AudioRoutingGraphModel();

        var fmt96 = new AudioFormat(96000, 24, 2, AudioEncoding.Pcm);
        var fmt48 = new AudioFormat(48000, 16, 2, AudioEncoding.Pcm);
        var cfg96 = new AudioStreamConfig(256, false, 96000, 24, 2);
        var cfg48 = new AudioStreamConfig(256, false, 48000, 16, 2);

        var outHeadphones = new OutputDeviceNode("out-sys-8", "Наушники", "dev-out-8", "Наушники", fmt96, cfg96) { Volume = 1.0f };
        var outSpeakers = new OutputDeviceNode("out-sys-6", "Колонки", "dev-out-6", "Колонки", fmt48, cfg48) { Volume = 1.0f, IsMuted = muteSpeakers };
        var outLine2 = new OutputDeviceNode("out-sys-2", "Line 2 MicDisc", "dev-out-2", "VAC2", fmt96, cfg96) { Volume = 1.0f };

        var inLine3 = new InputDeviceNode("in-sys-7", "Line 3 Music", "dev-in-7", "VAC3", fmt96, cfg96) { Volume = 1.0f };
        var inLine4 = new InputDeviceNode("in-sys-5", "Line 4 PCSound", "dev-in-5", "VAC4", fmt96, cfg96) { Volume = 1.0f };
        var inVoicemod = new InputDeviceNode("in-sys-3", "Микрофон Voicemod", "dev-in-3", "Voicemod", fmt48, cfg48) { Volume = 1.0f };
        var inLine1 = new InputDeviceNode("in-sys-1", "Line 1 Discord", "dev-in-1", "VAC1", fmt96, cfg96) { Volume = 2.0f };

        var rep2 = new AudioMixerNode("repeater-2", "Повторитель 2", 2, fmt96)
        {
            QualityMode = QualityMode.AutoBestSource,
            EnableSafetyLimiter = true,
            Volume = 1.0f
        };
        var rep3 = new AudioMixerNode("repeater-3", "Повторитель 3", 2, fmt96)
        {
            QualityMode = QualityMode.AutoBestSource,
            EnableSafetyLimiter = true,
            EnableKeepAlive = true,
            Volume = 1.0f
        };

        graph.AddNode(outHeadphones);
        graph.AddNode(outSpeakers);
        graph.AddNode(outLine2);
        graph.AddNode(inLine3);
        graph.AddNode(inLine4);
        graph.AddNode(inVoicemod);
        graph.AddNode(inLine1);
        graph.AddNode(rep2);
        graph.AddNode(rep3);

        graph.Connect("in-sys-1", "repeater-2");
        graph.Connect("in-sys-3", "repeater-2");
        graph.Connect("repeater-2", "out-sys-2");
        graph.Connect("in-sys-1", "repeater-3");
        graph.Connect("repeater-3", "out-sys-8");
        graph.Connect("in-sys-7", "repeater-3");
        graph.Connect("in-sys-5", "repeater-3");
        graph.Connect("repeater-3", "out-sys-6");

        return graph;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UserTopology_MultiRateMultiOutput_MixedPeriodsAndDrift_ZeroSteadyStateXrunsAndCleanAudio(bool muteSpeakers)
    {
        var graph = BuildUserVacMultiRateGraph(muteSpeakers);
        using var engine = new AudioGraphEngine(clientFactory: (dev, cfg) => new MockAudioStreamClient(dev, cfg));
        engine.EnableXrunProtection = true;
        engine.SetGraph(graph, bufferFrameSize: 256);
        engine.Start();

        var plan = engine.ActivePlan!;
        Assert.Equal(96000, plan.MasterSampleRate);
        Assert.Equal("out-sys-8", engine.MasterClockNodeId);

        // Configure realistic negotiated hardware periods matching VAC (MS=1 / MS=3), Voicemod (10ms), Headphones (256f)
        plan.SetCaptureHardwarePeriod("in-sys-7", 288);  // Line 3 (MS=1 -> 3ms @ 96k)
        plan.SetCaptureHardwarePeriod("in-sys-5", 576);  // Line 4 (MS=3 -> 6ms @ 96k)
        plan.SetCaptureHardwarePeriod("in-sys-1", 288);  // Line 1 (MS=3 -> 3ms @ 96k)
        plan.SetCaptureHardwarePeriod("in-sys-3", 480);  // Voicemod (10ms @ 48k)

        plan.SetRenderHardwarePeriod("out-sys-8", 256);  // Headphones (2.67ms @ 96k, Master)
        plan.SetRenderHardwarePeriod("out-sys-2", 288);  // VAC Line 2 (3ms @ 96k, Secondary)
        plan.SetRenderHardwarePeriod("out-sys-6", 480);  // Speakers (10ms @ 48k, Secondary)

        var endpoints = new List<EventClockEndpoint>
        {
            new("in-sys-7", true, 288, 2, 96000.0 * 1.00010, 0.0002, signalFreqHz: 0.0),
            new("in-sys-5", true, 576, 2, 96000.0 * 0.99988, 0.0007, signalFreqHz: 440.0),
            new("in-sys-1", true, 288, 2, 96000.0 * 1.00006, 0.0011, signalFreqHz: 0.0),
            new("in-sys-3", true, 480, 2, 48000.0 * 0.99990, 0.0015, signalFreqHz: 300.0),
            new("out-sys-8", false, 256, 2, 96000.0, 0.0000),
            new("out-sys-2", false, 288, 2, 96000.0 * 1.00012, 0.0009),
            new("out-sys-6", false, 480, 2, 48000.0 * 0.99988, 0.0021)
        };

        var scratch = new float[2048 * 2];
        bool resetDone = false;
        const double totalDurationSec = 1.60;
        const double warmupSec = 0.20;

        float prevHeadphoneL = 0f, maxHeadphoneStep = 0f, maxHeadphoneAmp = 0f;
        float prevLine2L = 0f, maxLine2Step = 0f, maxLine2Amp = 0f;
        float prevSpeakerL = 0f, maxSpeakerStep = 0f, maxSpeakerAmp = 0f;
        bool hasPrevHeadphone = false, hasPrevLine2 = false, hasPrevSpeaker = false;

        while (true)
        {
            EventClockEndpoint next = endpoints[0];
            for (int i = 1; i < endpoints.Count; i++)
            {
                if (endpoints[i].NextTimeSec < next.NextTimeSec)
                    next = endpoints[i];
            }

            if (next.NextTimeSec > totalDurationSec)
                break;

            if (!resetDone && next.NextTimeSec >= warmupSec)
            {
                plan.ResetAllXrunCounters();
                resetDone = true;
            }

            int floats = next.PacketFrames * next.Channels;
            Span<float> buf = scratch.AsSpan(0, floats);

            if (next.IsCapture)
            {
                if (next.SignalFreqHz > 0.0)
                {
                    double phaseInc = 2.0 * Math.PI * next.SignalFreqHz / next.EffectiveRateHz;
                    for (int f = 0; f < next.PacketFrames; f++)
                    {
                        float sample = (float)(Math.Sin(next.SinePhase) * 0.45);
                        next.SinePhase += phaseInc;
                        if (next.SinePhase >= 2.0 * Math.PI) next.SinePhase -= 2.0 * Math.PI;
                        buf[f * 2] = sample;
                        buf[f * 2 + 1] = sample;
                    }
                }
                else
                {
                    buf.Clear();
                }

                engine.HandleCaptureCallback(next.NodeId, buf, next.PacketFrames, next.Channels);
            }
            else
            {
                buf.Clear();
                engine.HandleRenderCallback(next.NodeId, buf, next.PacketFrames, next.Channels);

                if (resetDone)
                {
                    for (int f = 0; f < next.PacketFrames; f++)
                    {
                        float s = buf[f * 2];
                        if (next.NodeId == "out-sys-8")
                        {
                            maxHeadphoneAmp = MathF.Max(maxHeadphoneAmp, MathF.Abs(s));
                            if (hasPrevHeadphone) maxHeadphoneStep = MathF.Max(maxHeadphoneStep, MathF.Abs(s - prevHeadphoneL));
                            prevHeadphoneL = s;
                            hasPrevHeadphone = true;
                        }
                        else if (next.NodeId == "out-sys-2")
                        {
                            maxLine2Amp = MathF.Max(maxLine2Amp, MathF.Abs(s));
                            if (hasPrevLine2) maxLine2Step = MathF.Max(maxLine2Step, MathF.Abs(s - prevLine2L));
                            prevLine2L = s;
                            hasPrevLine2 = true;
                        }
                        else if (next.NodeId == "out-sys-6")
                        {
                            maxSpeakerAmp = MathF.Max(maxSpeakerAmp, MathF.Abs(s));
                            if (hasPrevSpeaker) maxSpeakerStep = MathF.Max(maxSpeakerStep, MathF.Abs(s - prevSpeakerL));
                            prevSpeakerL = s;
                            hasPrevSpeaker = true;
                        }
                    }
                }
            }

            next.Advance();
        }

        plan.GetTotalXrunCounts(out long totalUnderruns, out long totalOverruns);
        Assert.Equal(0, totalUnderruns);
        Assert.Equal(0, totalOverruns);

        // Clean continuous 440Hz sine on Headphones (96kHz) without clicks/pops
        Assert.True(maxHeadphoneAmp > 0.30f, $"Headphones expected signal > 0.30, got {maxHeadphoneAmp}");
        Assert.True(maxHeadphoneStep < 0.12f, $"Headphones detected discontinuity/click: max step {maxHeadphoneStep}");

        // Clean continuous 300Hz sine from Voicemod (48k -> 96k) on VAC Line 2 (Secondary output)
        Assert.True(maxLine2Amp > 0.30f, $"Line 2 expected signal > 0.30, got {maxLine2Amp}");
        Assert.True(maxLine2Step < 0.12f, $"Line 2 detected discontinuity/click: max step {maxLine2Step}");

        if (muteSpeakers)
        {
            Assert.True(maxSpeakerAmp < 0.001f, $"Muted speakers should output silence, got {maxSpeakerAmp}");
        }
        else
        {
            Assert.True(maxSpeakerAmp > 0.30f, $"Unmuted speakers (48kHz) expected signal > 0.30, got {maxSpeakerAmp}");
            Assert.True(maxSpeakerStep < 0.15f, $"Unmuted speakers detected discontinuity/click: max step {maxSpeakerStep}");
        }
    }

    [Fact]
    public void CrossRateMasterOutput_48kRenderOn96kPlan_ProducesFullBlockWithoutUnderrun()
    {
        var graph = new AudioRoutingGraphModel();
        var fmt96 = new AudioFormat(96000, 32, 2, AudioEncoding.IeeeFloat);
        var fmt48 = new AudioFormat(48000, 32, 2, AudioEncoding.IeeeFloat);
        var cfg96 = new AudioStreamConfig(256, false, 96000, 32, 2);
        var cfg48 = new AudioStreamConfig(256, false, 48000, 32, 2);

        graph.AddNode(new InputDeviceNode("in-96", "In96", "d1", "A1", fmt96, cfg96));
        graph.AddNode(new OutputDeviceNode("out-96", "Out96", "d2", "A2", fmt96, cfg96));
        graph.AddNode(new OutputDeviceNode("out-48", "Out48", "d3", "A3", fmt48, cfg48));
        graph.Connect("in-96", "out-96");
        graph.Connect("in-96", "out-48");

        using var engine = new AudioGraphEngine(clientFactory: (dev, cfg) => new MockAudioStreamClient(dev, cfg));
        engine.EnableXrunProtection = true;
        engine.SetGraph(graph, 256);
        engine.Start();

        // Stop the 96k master client so the 48k output takes over as master on the 96k plan
        engine.GetStreamClient("out-96")!.Stop();

        var capSpan = new float[2048 * 2];
        Array.Fill(capSpan, 0.25f);
        engine.HandleCaptureCallback("in-96", capSpan, 2048, 2);

        var out48Span = new float[256 * 2];
        engine.HandleRenderCallback("out-48", out48Span, 256, 2);

        var (u48, o48) = engine.GetNodeXrunCounts("out-48");
        Assert.Equal(0, u48);
        Assert.Equal(0, o48);
        Assert.Contains(out48Span, s => MathF.Abs(s) > 0.1f);
    }

    [Fact]
    public void CaptureStep_CriticallyDampedPiController_NoLimitCycleOscillationAt96k256()
    {
        var ring = new LockFreeSpscRingBuffer<float>(16384 * 2, elementAlignment: 2);
        using var pool = new AudioScratchBufferPool(2, 1024, 2);
        var ctx = new GraphExecutionContext(pool);

        var step = new CaptureStep("Line4", ring, 0, channels: 2, nodeSampleRate: 96000, masterSampleRate: 96000)
        {
            EnableXrunProtection = true,
            EnableDriftCompensation = true
        };
        step.SetHardwarePeriodFrames(576);

        double capTime = 0.0;
        double renTime = 0.0;
        double capRate = 96000.0 * (1.0 - 0.00012); // -120 ppm slower capture
        double renRate = 96000.0;
        var capBuf = new float[576 * 2];
        Array.Fill(capBuf, 0.5f);

        bool resetDone = false;
        double minRatio = double.MaxValue;
        double maxRatio = double.MinValue;

        while (renTime < 3.0)
        {
            if (capTime <= renTime)
            {
                step.NotifyCapturePacket(576);
                ring.Write(capBuf);
                capTime += 576.0 / capRate;
            }
            else
            {
                if (!resetDone && renTime >= 0.25)
                {
                    ring.ResetCounters();
                    resetDone = true;
                }

                ctx.FrameCount = 256;
                ctx.DeltaTimeSeconds = 256f / 96000f;
                ctx.ResetSlotFrames();
                step.Execute(ctx);

                if (resetDone && renTime >= 1.5)
                {
                    minRatio = Math.Min(minRatio, step.CurrentDriftRatio);
                    maxRatio = Math.Max(maxRatio, step.CurrentDriftRatio);
                }

                renTime += 256.0 / renRate;
            }
        }

        Assert.Equal(0, ring.UnderrunCount);
        Assert.Equal(0, ring.OverrunCount);
        Assert.InRange(minRatio, 0.9990, 1.0010);
        Assert.InRange(maxRatio, 0.9990, 1.0010);
    }

    [Fact]
    public void StartupRace_CaptureCallbackBeforeRenderStart_DoesNotPrematurelyExecuteGraph()
    {
        var graph = BuildUserVacMultiRateGraph(muteSpeakers: true);
        int renderStartCalls = 0;

        using var engine = new AudioGraphEngine(clientFactory: (dev, cfg) =>
        {
            var client = new MockAudioStreamClient(dev, cfg);
            if (!dev.IsCapture) renderStartCalls++;
            return client;
        });

        engine.SetGraph(graph, 256);
        engine.Start();

        Assert.Equal(3, renderStartCalls);
        Assert.NotNull(engine.MasterClockNodeId);

        // Sending a single capture packet while master render exists must NOT prematurely execute the graph
        var cap = new float[288 * 2];
        engine.HandleCaptureCallback("in-sys-7", cap, 288, 2);

        engine.ActivePlan!.GetTotalXrunCounts(out long underruns, out long overruns);
        Assert.Equal(0, underruns);
        Assert.Equal(0, overruns);
    }
}