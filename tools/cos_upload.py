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


failed = 0
for path in sys.argv[1:]:
    if not os.path.exists(path):
        print(f"SKIP  {os.path.basename(path)}  不存在")
        continue

    key = PREFIX + os.path.basename(path)
    size = os.path.getsize(path)
    started = time.time()

    try:
        # PartSize 单位 MB。143MB 的完整包必然分片，别调小。
        client.upload_file(
            Bucket=BUCKET,
            Key=key,
            LocalFilePath=path,
            PartSize=8,
            MAXThread=4,
            EnableMD5=False,
        )
    except Exception as exc:
        print(f"FAIL  {key}: {exc}")
        failed += 1
        continue

    elapsed = time.time() - started
    speed = size / elapsed / 1048576 if elapsed > 0 else 0
    # 传完立刻回读一次长度：桶权限配错、被中间层截断都靠这个发现
    remote = int(client.head_object(Bucket=BUCKET, Key=key)["Content-Length"])
    tag = "OK  " if remote == size else "坏  "
    if remote != size:
        failed += 1
    print(f"{tag}  {key}  {human(size)}  {elapsed:.1f}s  {speed:.1f}MB/s")

sys.exit(1 if failed else 0)
