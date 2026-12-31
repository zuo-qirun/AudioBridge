# AudioBridge 宣传片

30 秒，1920 × 1080，30 fps。可以[下载成片](https://github.com/zuo-qirun/AudioBridge/releases/download/v0.2.0/AudioBridge.mp4)或修改这里的 Remotion 工程。

## 渲染

在本目录执行以下命令。建议使用 Node.js 22.13+ 和 Windows 上的微软雅黑、Segoe UI 字体。

```powershell
npm ci
npm run check
npm run dev
```

预览完成后停止预览服务器，或在另一个终端执行以下命令。

```powershell
New-Item -ItemType Directory -Force ../artifacts/release | Out-Null
npm run render
```

如果已安装 Chrome，可把浏览器路径传给渲染命令。替换配乐后，在装有 Python 3 和 FFmpeg 的环境中运行 `python levels.py` 更新每帧的音量数据。

## 素材

- 手机画面来自 Android 12 模拟器上的正式 APK，电脑界面截自 Windows 客户端。局部裁切和控件动画用来演示操作，托盘片段为示意动画。
- 片尾二维码指向本项目的 GitHub 最新版本页面，所有画面都不包含配对凭据。
- 耳机和波形由 SVG 绘制。原声电子配乐使用 Sound 生成。Remotion 及其他工具沿用各自的许可证。
