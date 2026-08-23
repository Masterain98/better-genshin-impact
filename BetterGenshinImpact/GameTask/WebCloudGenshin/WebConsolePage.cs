namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

/// <summary>
/// 网页云原神控制台页面（内嵌资源，避免额外部署文件）。
/// 通过同源 ws://&lt;host&gt;/console 连接到 BetterGI 桥接服务，实时接收 BGI 日志。
/// </summary>
public static class WebConsolePage
{
    public const string Html = @"<!DOCTYPE html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8' />
<meta name='viewport' content='width=device-width, initial-scale=1' />
<title>BetterGI 网页云控制台</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; }
  html, body { margin: 0; height: 100%; background: #0e1116; color: #c9d1d9; font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, 'Liberation Mono', monospace; }
  #app { display: flex; flex-direction: column; height: 100vh; }
  header { display: flex; align-items: center; gap: 12px; padding: 10px 14px; background: #161b22; border-bottom: 1px solid #30363d; }
  header h1 { font-size: 14px; margin: 0; font-weight: 600; color: #e6edf3; }
  #status { font-size: 12px; padding: 2px 8px; border-radius: 10px; background: #6e2020; color: #ffd7d7; }
  #status.on { background: #1f6f2e; color: #d7ffd9; }
  .spacer { flex: 1; }
  button { background: #21262d; color: #c9d1d9; border: 1px solid #30363d; border-radius: 6px; padding: 4px 10px; font: inherit; font-size: 12px; cursor: pointer; }
  button:hover { background: #30363d; }
  #log { flex: 1; overflow: auto; padding: 8px 12px; font-size: 12.5px; line-height: 1.55; white-space: pre-wrap; word-break: break-word; }
  .row { display: flex; gap: 8px; padding: 1px 0; border-bottom: 1px solid rgba(48,54,61,0.35); }
  .row .t { color: #6e7681; flex: 0 0 auto; }
  .row .lv { flex: 0 0 56px; font-weight: 600; }
  .row .src { flex: 0 0 280px; color: #8b949e; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .row .msg { flex: 1; }
  .lv.Information { color: #58a6ff; }
  .lv.Warning { color: #d29922; }
  .lv.Error { color: #f85149; }
  .lv.Debug { color: #8b949e; }
  .lv.Fatal { color: #ff7b72; }
  .exc { color: #f85149; padding: 2px 0 4px 64px; white-space: pre-wrap; }
  #banner { display: none; padding: 6px 14px; background: #6e2020; color: #ffd7d7; font-size: 12px; }
  footer { padding: 6px 14px; background: #161b22; border-top: 1px solid #30363d; font-size: 11px; color: #6e7681; display: flex; gap: 16px; }
</style>
</head>
<body>
<div id='app'>
  <header>
    <h1>BetterGI 网页云控制台</h1>
    <span id='status'>未连接</span>
    <span class='spacer'></span>
    <button id='clear'>清空</button>
    <button id='autoscroll'>自动滚动：开</button>
  </header>
  <div id='banner'>桥接服务已停止（BGI 已停止或已切换模式）。</div>
  <div id='log'></div>
  <footer>
    <span id='count'>日志：0</span>
    <span id='clients'>控制台客户端：0</span>
    <span>连接地址：<span id='addr'></span></span>
  </footer>
</div>
<script>
(function () {
  var logEl = document.getElementById('log');
  var statusEl = document.getElementById('status');
  var bannerEl = document.getElementById('banner');
  var countEl = document.getElementById('count');
  var clientsEl = document.getElementById('clients');
  var addrEl = document.getElementById('addr');
  var maxLogEntries = 1000;
  var autoscroll = true;
  var count = 0;

  document.getElementById('addr').textContent = location.host + ' /console';
  document.getElementById('autoscroll').onclick = function () {
    autoscroll = !autoscroll;
    this.textContent = '自动滚动：' + (autoscroll ? '开' : '关');
  };
  document.getElementById('clear').onclick = function () { logEl.innerHTML = ''; count = 0; updateCount(); };

  function updateCount() { countEl.textContent = '日志：' + count; }
  function setStatus(on) {
    statusEl.textContent = on ? '已连接' : '未连接';
    statusEl.className = on ? 'on' : '';
  }
  function nearBottom() { return logEl.scrollHeight - logEl.scrollTop - logEl.clientHeight < 40; }

  function append(entry) {
    var entryEl = document.createElement('div');
    entryEl.className = 'entry';
    var row = document.createElement('div');
    row.className = 'row';
    var date = new Date(entry.Timestamp);
    var ts = date.toLocaleTimeString('zh-CN', { hour12: false }) + '.' +
      String(date.getMilliseconds()).padStart(3, '0');
    var t = document.createElement('span'); t.className = 't'; t.textContent = ts;
    var lv = document.createElement('span'); lv.className = 'lv ' + (entry.Level || 'Information'); lv.textContent = entry.Level || '';
    var src = document.createElement('span'); src.className = 'src'; src.textContent = entry.Source || '';
    var msg = document.createElement('span'); msg.className = 'msg'; msg.textContent = entry.Message || '';
    row.appendChild(t); row.appendChild(lv); row.appendChild(src); row.appendChild(msg);
    entryEl.appendChild(row);
    if (entry.Exception) {
      var exc = document.createElement('div'); exc.className = 'exc'; exc.textContent = entry.Exception;
      entryEl.appendChild(exc);
    }
    logEl.appendChild(entryEl);
    count++;
    while (count > maxLogEntries && logEl.firstElementChild) {
      logEl.firstElementChild.remove();
      count--;
    }
    updateCount();
    if (autoscroll && nearBottom()) logEl.scrollTop = logEl.scrollHeight;
  }

  var ws = null, retry = 0, timer = null;
  function connect() {
    var url = ((location.protocol === 'https:') ? 'wss://' : 'ws://') + location.host + '/console' + location.search;
    try { ws = new WebSocket(url); } catch (e) { schedule(); return; }
    ws.onopen = function () { setStatus(true); bannerEl.style.display = 'none'; retry = 0; };
    ws.onmessage = function (ev) {
      var m; try { m = JSON.parse(ev.data); } catch (e) { return; }
      if (m.type === 'log' && m.entry) append(m.entry);
      else if (m.type === 'server_shutdown') { setStatus(false); bannerEl.style.display = 'block'; }
      else if (m.type === 'clients') { clientsEl.textContent = '控制台客户端：' + (m.count || 0); }
    };
    ws.onclose = function () { setStatus(false); schedule(); };
    ws.onerror = function () { try { ws.close(); } catch (e) {} };
  }
  function schedule() { if (timer) return; retry = Math.min(retry + 1, 6); timer = setTimeout(function () { timer = null; connect(); }, 500 * retry); }
  connect();
  updateCount();
})();
</script>
</body>
</html>";
}
