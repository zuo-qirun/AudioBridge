package dev.audiobridge;
import android.os.SharedMemory;
interface ICapture {
    String start() = 1;
    byte[] readFrame() = 2;
    void stop() = 3;
    void attach(in SharedMemory memory) = 4;
    int readBatch() = 5;
    void destroy() = 16777114;
}
