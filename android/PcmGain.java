package local.audiodelivery;

final class PcmGain {
    // Stereo PCM16-LE follows the 16-byte network header. Ramp both channels
    // together over one packet to avoid a click as the slider moves.
    static void apply(byte[] packet, int from, int to) {
        if (from == 100 && to == 100) return;
        int frames = (packet.length - 16) / 4;
        int weight = from * frames;
        for (int i = 16; i < packet.length; i += 4) {
            weight += to - from;
            for (int channel = i; channel < i + 4; channel += 2) {
                int sample = (packet[channel + 1] << 8) | (packet[channel] & 255);
                int scaled = sample * weight / (100 * frames);
                packet[channel] = (byte) scaled;
                packet[channel + 1] = (byte) (scaled >> 8);
            }
        }
    }
}
