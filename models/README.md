# 通用三风扇显卡

![通用显卡正面](front.png)

所有显卡默认使用 [openstorm.glb](openstorm.glb)。驱动报告一路转速时，三个风扇同步转动。两路时，第一个通道驱动左右风扇，第二个通道驱动中间风扇。三路以上取按通道编号排列的前三路。零转速和缺少数据时对应风扇停转。此分组只影响画面，调速使用实际 NVML 通道。

下图展示三种灯位与分层视角。实际亮灯范围由[板卡映射](../docs/hardware.md)决定。

| 侧面 | 背板 | 性能 |
| --- | --- | --- |
| ![侧面灯条](side.png) | ![背板灯带](rear.png) | ![分层视角](exploded.png) |

## 导入外观

在「设置 → 设备与诊断 → 导入 3D 模型」选择单个 GLB。程序校验文件和网格，按当前 PCI 型号保存到 `%LOCALAPPDATA%\Z-OpenStorm\Models`。选择「恢复通用模型」可移除本地覆盖。

## 提交到 GitHub

1. 从通用模型或自己的模型开始。按下表给部件命名，应用旋转、缩放和父级变换。风扇轴心使用局部原点。
2. 在 GLB 的 `asset.extras.openStorm` 写入下方对象。专用外观也可将 `board` 改为 PCI 标识，例如 `10DE-1E07-19DA-2513`，仅可导入到该型号。
3. 提交 PR 时附上模型、预览、素材来源和再分发许可。发行包只收录通用模型。

```json
{ "version": 1, "board": "universal" }
```

## GLB 约定 v1

采用 glTF 2.0 单场景、自包含 BIN，坐标单位为米。卡身居中，长度沿 X，挡板朝 −X，侧标朝 +Y，主风扇朝 +Z。建议展示长度约 0.30 m。节点平铺，每个节点有名称、mesh 和可选的 translation。名称用点分隔，首段决定部件行为。

| 节点名称 | 行为 |
| --- | --- |
| `rotor.1.front` 至 `rotor.3.front` | 从左到右的风扇，绕局部 Z 轴转动，translation.z 区分正反面 |
| `side` 或 `logo`、`bezel` | 侧面灯条与可选的灯罩反光面，沿节点 X 轴展开 |
| `ring.1` 至 `ring.3` | 每个风扇灯圈单独一个节点，沿 XY 平面围绕节点包围盒中心运动 |
| `rear` | 背板灯带，沿节点 X 轴展开 |
| `backplate`、`pcb`、`die` | 背板与板身分离，核心随板身移动 |
| `cooler`、`shroud` | 散热器与外壳向正面移出 |
| 其他 | 随整卡运动 |

每个文件最多 16 MiB、128 个节点、128 个 mesh、512 个图元、20 万个三角形。使用 TRIANGLES、float32 VEC3 POSITION，索引可省略或使用 uint16、uint32。支持交错顶点。实时渲染采用面法线、双面、基础色、金属度和粗糙度。贴图、骨骼、稀疏访问器和节点层级在 v1 范围之外。控制器身份和写入权限由硬件后端独立判断。

## 重建与检查

[建模源稿](build_card.py) 使用 Python 3.11、NumPy 和 xatlas 0.0.11。运行 `python models/build_card.py` 重建网格与 UV。

[Arachne](https://github.com/AvroraCL/arachne) 可用于编辑命名材质槽。导出后保留板卡标记、部件名称和转轴。可选用其 [CLI](https://github.com/AvroraCL/arachne/blob/main/docs/cli-modeling.md) 检查材质引用。

```powershell
arachne part check-materials --glb models/openstorm.glb --json
```
