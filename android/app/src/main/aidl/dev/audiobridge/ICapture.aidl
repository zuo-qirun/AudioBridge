package dev.audiobridge;
interface ICapture {
    String start() = 1;
    byte[] readFrame() = 2;
    void stop() = 3;
    void destroy() = 16777114;
}
