// EntryLens · 快速试用通道（Cloudflare Worker）
//
// 作用：浏览器/客户端只认识一个叫 el-lite 的模型别名，真实厂商、真实模型名、
// Key 都留在这个 Worker 里。客户端拿不到 Key，也看不出背后是谁。
//
// 部署：Workers & Pages → 新建 Worker → 粘贴本文件 → 设置里加环境变量
//   SF_KEY        硅基流动的 Key（选 Secret，别选 Text）
//   ENABLED       "true" 开 / "false" 关（关掉后客户端应引导用户自备 Key）
//   DAILY_TOTAL   全局每天最多调用次数，默认 200
//   DAILY_DEVICE  单设备每天上限，默认 20
//   REAL_MODEL    真实模型，默认 deepseek-ai/DeepSeek-V4-Flash
// 再绑定一个 KV 命名空间，变量名 QUOTA（存每日计数）。

const ALIAS = 'el-lite';
const UPSTREAM = 'https://api.siliconflow.cn/v1/chat/completions';

const DEFAULT_TOTAL = 200;
const DEFAULT_DEVICE = 20;
const DEFAULT_MODEL = 'deepseek-ai/DeepSeek-V4-Flash';
const MAX_TOKENS_CAP = 800;
const MAX_MESSAGES = 6;
const MAX_CHARS = 3000;

export default {
  async fetch(request, env) {
    if (request.method !== 'POST') return fail(405, '只接受 POST。');
    if (String(env.ENABLED).toLowerCase() !== 'true') return fail(503, '试用通道已关闭。');
    if (!env.SF_KEY) return fail(503, '试用通道未配置。');
    if (!env.QUOTA) return fail(503, '试用通道未配置。');

    let payload;
    try {
      payload = await request.json();
    } catch {
      return fail(400, '请求格式不对。');
    }

    // 只认别名：客户端传真名一律拒，免得被拿去跑贵的模型
    if (payload.model !== ALIAS) return fail(400, '不支持的模型。');

    const messages = sanitizeMessages(payload.messages);
    if (!messages) return fail(400, '请求内容过长或为空。');

    const device = (request.headers.get('X-EL-Device') || 'anon').slice(0, 64);
    const day = beijingDay();
    const totalLimit = num(env.DAILY_TOTAL, DEFAULT_TOTAL);
    const deviceLimit = num(env.DAILY_DEVICE, DEFAULT_DEVICE);

    // 全局限额先查：它是成本闸门，单设备限额只是体面
    const usedTotal = num(await env.QUOTA.get(`tot:${day}`), 0);
    if (usedTotal >= totalLimit) return fail(429, '今天的试用次数用完了，明天再来，或者在设置里填自己的 Key。');

    const deviceKey = `dev:${day}:${device}`;
    const usedDevice = num(await env.QUOTA.get(deviceKey), 0);
    if (usedDevice >= deviceLimit) return fail(429, '这台设备的试用次数用完了，明天再来，或者在设置里填自己的 Key。');

    await bump(env.QUOTA, `tot:${day}`, usedTotal);
    await bump(env.QUOTA, deviceKey, usedDevice);

    const body = {
      model: env.REAL_MODEL || DEFAULT_MODEL,
      messages,
      stream: payload.stream === true,
      max_tokens: Math.min(num(payload.max_tokens, 600), MAX_TOKENS_CAP),
      temperature: clamp(num(payload.temperature, 0.7), 0, 1.5),
    };

    let upstream;
    try {
      upstream = await fetch(UPSTREAM, {
        method: 'POST',
        headers: {
          Authorization: `Bearer ${env.SF_KEY}`,
          'Content-Type': 'application/json',
        },
        body: JSON.stringify(body),
      });
    } catch {
      return fail(502, '试用通道连不上上游，稍后再试。');
    }

    // 失败一律换成本地文案：上游的报错里带着平台名、余额、模型全名，
    // 原样透出去等于把「背后是谁」写在脸上。
    if (!upstream.ok) {
      await upstream.text();
      return fail(upstream.status === 429 ? 429 : 502, '试用通道暂时不可用，稍后再试。');
    }

    if (body.stream) {
      return new Response(upstream.body, {
        status: 200,
        headers: {
          'Content-Type': 'text/event-stream',
          'Cache-Control': 'no-cache',
        },
      });
    }

    // 非流式：剔掉 id、model、usage 里的细节，只留 choices
    let data;
    try {
      data = await upstream.json();
    } catch {
      return fail(502, '试用通道返回格式异常。');
    }

    const content = data?.choices?.[0]?.message?.content ?? '';
    return Response.json({
      id: 'el',
      object: 'chat.completion',
      model: ALIAS,
      choices: [{ index: 0, message: { role: 'assistant', content }, finish_reason: 'stop' }],
    });
  },
};

function fail(status, message) {
  return Response.json({ error: { message, type: 'el_free_channel' } }, { status });
}

function sanitizeMessages(raw) {
  if (!Array.isArray(raw) || raw.length === 0) return null;

  const kept = [];
  for (const item of raw.slice(-MAX_MESSAGES)) {
    if (!item || typeof item.content !== 'string') continue;
    const content = item.content.slice(0, MAX_CHARS);
    if (!content) continue;
    kept.push({ role: item.role === 'assistant' ? 'assistant' : 'user', content });
  }

  return kept.length > 0 ? kept : null;
}

async function bump(kv, key, current) {
  // KV 没有原子自增，并发下会少记几次。配额是软上限，够用；
  // 真要做到一次不差得换 Durable Objects，为了几十个人的量不值当。
  await kv.put(key, String(current + 1), { expirationTtl: 172800 });
}

function beijingDay() {
  return new Date(Date.now() + 8 * 3600 * 1000).toISOString().slice(0, 10);
}

function num(value, fallback) {
  const n = Number(value);
  return Number.isFinite(n) ? n : fallback;
}

function clamp(n, min, max) {
  return Math.min(Math.max(n, min), max);
}
