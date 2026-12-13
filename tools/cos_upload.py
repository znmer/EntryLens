"""把更新包传到 COS 静态源。密钥只从环境变量读，不进仓库、不落盘。

调用方是 tools/upload-updates.ps1，它负责从 %USERPROFILE%\\.entrylens\\cos.env
读密钥并注入环境变量，再经 `uv run --with cos-python-sdk-v5` 启动本脚本。

为什么不用 coscli：coscli 的发行包挂在 GitHub Releases 上，而国内正好下不动
（这也是当初要换掉 GitHub 更新源的原因）。Python SDK 走 PyPI 镜像，稳。
"""

import os
import sys
import time

from qcloud_cos import CosConfig, CosS3Client

BUCKET = os.environ.get("COS_BUCKET", "entrylens-1553053251")
REGION = os.environ.get("COS_REGION", "ap-guangzhou")
PREFIX = os.environ.get("COS_PREFIX", "win/")

config = CosConfig(
    Region=REGION,
    SecretId=os.environ["COS_SECRET_ID"],
    SecretKey=os.environ["COS_SECRET_KEY"],
    Scheme="https",
    Token=None,
)
client = CosS3Client(config)


def human(n: int) -> str:
    return f"{n / 1048576:.1f}MB" if n >= 1048576 else f"{n / 1024:.0f}KB"


for path in sys.argv[1:]:
    if not os.path.exists(path):
        print(f"SKIP  {os.path.basename(path)}  不存在")
        continue

    key = PREFIX + os.path.basename(path)
    size = os.path.getsize(path)
    started = time.time()

    try:
        # 分片 4MB、并发 2。8MB×4 线程在 0.5MB/s 的上行下单片容易超时，
        # 全部重试耗尽就报 "some upload_part fail"，实测 4MB×2 反而稳。
        client.upload_file(
            Bucket=BUCKET,
            Key=key,
            LocalFilePath=path,
            PartSize=4,
            MAXThread=2,
            EnableMD5=False,
        )
    except Exception as exc:
        # 一个包传不上去就别再往下传了：调用方把清单放在最后，
        # 这里停下正好挡住「清单已更新、包还没到」的空档。
        print(f"FAIL  {key}: {exc}")
        sys.exit(1)

    elapsed = time.time() - started
    speed = size / elapsed / 1048576 if elapsed > 0 else 0
    # 传完立刻回读一次长度：桶权限配错、被中间层截断都靠这个发现
    remote = int(client.head_object(Bucket=BUCKET, Key=key)["Content-Length"])
    tag = "OK  " if remote == size else "坏  "
    print(f"{tag}  {key}  {human(size)}  {elapsed:.1f}s  {speed:.1f}MB/s")
    if remote != size:
        sys.exit(1)

sys.exit(0)
