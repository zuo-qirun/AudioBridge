import dev.audiobridge.BatchReader;
import dev.audiobridge.PacketWriter;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.locks.LockSupport;

// Runs as a temporary app_process on a test phone. Use only synthetic PCM,
// the installed APK's actual framing/encryption and a disposable test session.
public final class WifiProbe {
    private static final ByteBuffer pcm = ByteBuffer.allocateDirect(8192).order(ByteOrder.LITTLE_ENDIAN);
    private static int frame;

    private static int capture() {
        pcm.clear();
        for (int i = 0; i < 1024; i++) {
            short value = (short)(10000 + (frame++ & 8191));
            pcm.putShort(value);
            pcm.putShort((short)-value);
        }
        return 4096;
    }

    private static void until(long time) {
        long left;
        while ((left = time - System.nanoTime()) > 0) LockSupport.parkNanos(left);
    }

    public static void main(String[] args) throws Exception {
        final int seconds = Integer.parseInt(args[2]);
        if (seconds < 5 || seconds > 900) throw new IllegalArgumentException();
        InetAddress pc = InetAddress.getByName(args[1]);
        BufferedReader input = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII));
        PacketWriter writer = new PacketWriter(input.readLine());
        Thread watchdog = new Thread(() -> {
            try { input.read(); } catch (Exception ignored) {}
            System.exit(1); // Stop sending if the host closes the ADB session.
        });
        watchdog.setDaemon(true);
        watchdog.start();
        BatchReader batches = new BatchReader(pcm.asReadOnlyBuffer(), WifiProbe::capture);
        try (DatagramSocket socket = new DatagramSocket(0, InetAddress.getByName(args[0]))) {
            socket.setSoTimeout(10000);
            System.out.println("PORT " + socket.getLocalPort());
            System.out.flush();
            DatagramPacket hello = new DatagramPacket(new byte[64], 64);
            socket.receive(hello);
            if (!pc.equals(hello.getAddress()) || !args[3].equals(new String(hello.getData(), 0,
                    hello.getLength(), StandardCharsets.US_ASCII))) throw new IllegalStateException();
            socket.connect(pc, hello.getPort());
            System.out.println("READY");
            System.out.flush();
            try { socket.setTrafficClass(32 << 2); } catch (Exception ignored) {}
            byte[] bytes = new byte[984];
            DatagramPacket packet = new DatagramPacket(bytes, bytes.length, pc, hello.getPort());
            boolean impair = args[4].equals("spikes");
            boolean stalls = args[4].equals("stalls");
            long start = System.nanoTime();
            int seq = 0, skipped = 0;
            for (long batch = 1; seq < seconds * 200; batch++) {
                long elapsed = batch * 1024 * 1000000000L / 48000L;
                long time = start + elapsed;
                // A sender-side pause followed by the accumulated backlog.
                if (impair && batch % 563 == 280) time += (batch / 563 % 2 == 0 ? 32 : 55) * 1000000L;
                if (stalls) {
                    long phase = elapsed % 37000000000L;
                    // Reproduce four consecutive in-order radio stalls, then
                    // allow a quiet interval for the queue to settle again.
                    if (phase >= 10000000000L && phase < 10284000000L) time += 10284000000L - phase;
                    if (phase >= 10380000000L && phase < 10590000000L) time += 10590000000L - phase;
                    if (phase >= 10680000000L && phase < 10940000000L) time += 10940000000L - phase;
                    if (phase >= 11000000000L && phase < 11673000000L) time += 11673000000L - phase;
                }
                until(time);
                while ((seq + 1) * 240L <= batch * 1024 && seq < seconds * 200) {
                    packet.setLength(writer.wrapInto(batches.next(), bytes));
                    if (impair && seq % 3023 == 1189) skipped++;
                    else socket.send(packet);
                    seq++;
                }
            }
            System.out.println("SENT " + (seq - skipped) + " SKIPPED " + skipped);
        }
    }
}
