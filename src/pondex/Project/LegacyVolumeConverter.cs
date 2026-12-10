namespace pondex.Project;

internal static class LegacyVolumeConverter
{
    internal const int MasterMaximum = 1000;
    internal const int IndividualMaximum = 100;

    internal static float MasterGain(int masterVolume) => CombinedGain(IndividualMaximum, masterVolume);

    internal static float IndividualGain(int individualVolume, int masterVolume, float masterGain)
    {
        // At zero MASTER, keep the cue's nominal level for later editing.
        if (masterGain == 0) { return CombinedGain(individualVolume, MasterMaximum); }

        return CombinedGain(individualVolume, masterVolume) / masterGain;
    }

    private static float CombinedGain(int individualVolume, int masterVolume)
    {
        if (individualVolume == 0 || masterVolume == 0) { return 0; }

        // PonDashiKun 1.7.0 passes the product to Ayame before its squared attenuation.
        // Round toward more attenuation to cover the native math's truncation to hundredths of a decibel.
        var input = individualVolume * masterVolume / (float)MasterMaximum;
        var distance = IndividualMaximum - (double)input;
        return (float)Math.Pow(10, -Math.Ceiling(distance * distance) / 2000);
    }
}
