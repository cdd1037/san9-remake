# SRC-KOEIWMA-SAN9TC-001：koeiwma.dll

- 来源：用户工作区繁中 PK 安装目录，`private/game-files/koeiwma.dll`；发布者 KOEI，识别日期2026-10-23。
- 文件大小：90,112字节；文件版本`1.0.0.0`。
- SHA-256：`3362F228C2EFE497D13C4647C97E500315365540818CD5FC14D18B771305BB99`。
- 格式：原生32位PE，x86，映像基址`0x10000000`。
- 原取证工具：IDA Pro 9.4／Hex-Rays 9.4.0.260915。
- 主库：[Ghidra 工程](../ghidra/README.md)中的 `/koeiwma.dll`。
- 许可：商业游戏二进制，仅本地研究，不得提交或再分发。

本次仅核对结局实际调用的`WmaAudioStop`及其渐停实现，结论与标注回读见[RE-0181](../findings/RE-SAN9PK-0181.md#结局渐停与混合核对2026-10-23)。静态证据支持参数和等待时间；没有对原作音频设备输出做实录对照，不据此声称听感完全一致。
