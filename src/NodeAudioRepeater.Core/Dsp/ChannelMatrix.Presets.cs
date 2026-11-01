namespace NodeAudioRepeater.Core.Dsp;

public sealed partial class ChannelMatrix
{
    public static ChannelMatrix CreateIdentity(int channels)
    {
        float[] weights = new float[channels * channels];
        for (int i = 0; i < channels; i++)
        {
            weights[i * channels + i] = 1.0f;
        }
        return new ChannelMatrix(channels, channels, weights);
    }

    public static ChannelMatrix CreateStereoToMono(bool equalEnergy = false)
    {
        float coeff = equalEnergy ? SqrtHalf : 0.5f;
        float[] weights = [coeff, coeff];
        return new ChannelMatrix(2, 1, weights);
    }

    public static ChannelMatrix CreateMonoToStereo()
    {
        float[] weights = [1.0f, 1.0f];
        return new ChannelMatrix(1, 2, weights);
    }

    /// <summary>
    /// ITU-R BS.775 5.1 to Stereo Downmix matrix.
    /// Channels: [L, R, C, LFE, Ls, Rs] -> [Lt, Rt]
    /// </summary>
    public static ChannelMatrix Create5Point1ToStereo(bool includeLfe = false, float lfeGain = SqrtHalf, bool normalize = false)
    {
        float lfeCoeff = includeLfe ? lfeGain : 0.0f;
        float norm = normalize ? (1.0f / (1.0f + SqrtHalf + SqrtHalf + (includeLfe ? lfeCoeff : 0.0f))) : 1.0f;

        float[] weights = [
            // Lt: L + 0.7071 C + 0.7071 Ls (+ LFE)
            1.0f * norm, 0.0f, SqrtHalf * norm, lfeCoeff * norm, SqrtHalf * norm, 0.0f,
            // Rt: R + 0.7071 C + 0.7071 Rs (+ LFE)
            0.0f, 1.0f * norm, SqrtHalf * norm, lfeCoeff * norm, 0.0f, SqrtHalf * norm
        ];

        return new ChannelMatrix(6, 2, weights);
    }

    /// <summary>
    /// ITU-R BS.775 7.1 to Stereo Downmix matrix.
    /// Channels: [L, R, C, LFE, Lb, Rb, Ls, Rs] -> [Lt, Rt]
    /// </summary>
    public static ChannelMatrix Create7Point1ToStereo(bool includeLfe = false, float lfeGain = SqrtHalf, bool normalize = false)
    {
        float lfeCoeff = includeLfe ? lfeGain : 0.0f;
        float norm = normalize ? (1.0f / (1.0f + SqrtHalf + 2.0f * SqrtHalf + (includeLfe ? lfeCoeff : 0.0f))) : 1.0f;

        float[] weights = [
            // Lt: L + 0.7071 C + 0.7071 Lb + 0.7071 Ls (+ LFE)
            1.0f * norm, 0.0f, SqrtHalf * norm, lfeCoeff * norm, SqrtHalf * norm, 0.0f, SqrtHalf * norm, 0.0f,
            // Rt: R + 0.7071 C + 0.7071 Rb + 0.7071 Rs (+ LFE)
            0.0f, 1.0f * norm, SqrtHalf * norm, lfeCoeff * norm, 0.0f, SqrtHalf * norm, 0.0f, SqrtHalf * norm
        ];

        return new ChannelMatrix(8, 2, weights);
    }

    /// <summary>
    /// 7.1 to 5.1 Surround downmixing matrix folding rear and side surrounds.
    /// Channels: [L, R, C, LFE, Lb, Rb, Ls, Rs] -> [L, R, C, LFE, Ls_5.1, Rs_5.1]
    /// </summary>
    public static ChannelMatrix Create7Point1To5Point1()
    {
        float[] weights = new float[6 * 8];
        weights[0 * 8 + 0] = 1.0f;
        weights[1 * 8 + 1] = 1.0f;
        weights[2 * 8 + 2] = 1.0f;
        weights[3 * 8 + 3] = 1.0f;
        weights[4 * 8 + 4] = SqrtHalf;
        weights[4 * 8 + 6] = SqrtHalf;
        weights[5 * 8 + 5] = SqrtHalf;
        weights[5 * 8 + 7] = SqrtHalf;

        return new ChannelMatrix(8, 6, weights);
    }

    /// <summary>
    /// Stereo to 5.1 direct front distribution matrix.
    /// Channels: [L, R] -> [L, R, C, LFE, Ls, Rs]
    /// </summary>
    public static ChannelMatrix CreateStereoTo5Point1(bool distributeSurrounds = false)
    {
        float[] weights = new float[6 * 2];
        weights[0 * 2 + 0] = 1.0f;
        weights[1 * 2 + 1] = 1.0f;
        if (distributeSurrounds)
        {
            weights[4 * 2 + 0] = SqrtHalf;
            weights[5 * 2 + 1] = SqrtHalf;
        }
        return new ChannelMatrix(2, 6, weights);
    }
}