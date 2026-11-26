using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.Web.WebView2.Core;

namespace TaskbarHost
{
    /// <summary>注入页面的 window.electronAPI 兼容层 + 原生侧消息解析。</summary>
    public static class Shim
    {
        public const string Script = @"
(() => {
  if (window.electronAPI) return;
  let seq = 0;
  const pending = new Map();
  const listeners = { touchpad: [] };
  window.chrome.webview.addEventListener('message', (e) => {
    const d = e.data;
    if (!d || typeof d !== 'object') return;
    if (d.event) {
      (listeners[d.event] || []).forEach((f) => { try { f(d.value); } catch {} });
      return;
    }
    if (d.id !== undefined && pending.has(d.id)) {
      const { resolve, reject } = pending.get(d.id);
      pending.delete(d.id);
      if (d.error) reject(new Error(d.error));
      else resolve(d.result);
    }
  });
  const call = (method, ...args) => new Promise((resolve, reject) => {
    const id = ++seq;
    pending.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, method, args });
  });
  window.electronAPI = {
    listTaskbarShortcuts: () => call('listTaskbarShortcuts'),
    launchTaskbarShortcut: (p) => call('launchTaskbarShortcut', p),
    removeTaskbarShortcut: (p) => call('removeTaskbarShortcut', p),
    listOpenWindows: () => call('listOpenWindows'),
    toggleOpenWindow: (h) => call('toggleOpenWindow', h),
    closeOpenWindow: (h) => call('closeOpenWindow', h),
    openWindowMenu: (canPin, pinned) => call('openWindowMenu', canPin, pinned),
    pinTaskbarShortcut: (p) => call('pinTaskbarShortcut', p),
    launchExePath: (p) => call('launchExePath', p),
    listTrayIcons: () => call('listTrayIcons'),
    barInfo: () => call('barInfo'),
    clickTrayIcon: (id) => call('clickTrayIcon', id),
    trayIconMenu: () => call('trayIconMenu'),
    closeTrayApp: (id) => call('closeTrayApp', id),
    getTaskbarBattery: () => call('getTaskbarBattery'),
    getTaskbarMemory: () => call('getTaskbarMemory'),
    getTaskbarVolume: () => call('getTaskbarVolume'),
    setTaskbarVolume: (p) => call('setTaskbarVolume', p),
    toggleTaskbarMute: () => call('toggleTaskbarMute'),
    toggleVolumePopup: () => call('toggleVolumePopup'),
    togglePageMenu: () => call('togglePageMenu'),
    toggleActivityPopup: () => call('toggleActivityPopup'),
    toggleNotifyPopup: () => call('toggleNotifyPopup'),
    toggleSchedulePopup: () => call('toggleSchedulePopup'),
    openAppPage: (t) => call('openAppPage', t),
    openExternalUrl: (u) => call('openExternalUrl', u),
    openTaskManager: () => call('openTaskManager'),
    openBluetoothSettings: () => call('openBluetoothSettings'),
    btHeadsetStatus: () => call('btHeadsetStatus'),
    toggleBtHeadset: () => call('toggleBtHeadset'),
    btHeadsetMenu: () => call('btHeadsetMenu'),
    quitDesktopApp: () => call('quitDesktopApp'),
    showDesktopSubtitle: (t) => call('showDesktopSubtitle', t),
    taskbarAlert: (t) => call('taskbarAlert', t),
    taskbarConfirm: (t) => call('taskbarConfirm', t),
    toggleTouchKeyboard: () => call('toggleTouchKeyboard'),
    sleepDisplay: () => call('sleepDisplay'),
    toggleVirtualTouchpad: () => call('toggleVirtualTouchpad'),
    sendVirtualTouchpad: (i) => call('sendVirtualTouchpad', i),
    onVirtualTouchpad: (cb) => {
      listeners.touchpad.push(cb);
      return () => { listeners.touchpad = listeners.touchpad.filter((f) => f !== cb); };
    },
  };
  console.info('[TaskbarHost] electronAPI shim ready');
})();
";

        static readonly System.Web.Script.Serialization.JavaScriptSerializer Ser = new();

        /// <summary>解析页面发来的 {id, method, args} 并派发给 Bridge（后台线程执行）。</summary>
        public static void Handle(WebViewForm source, Bridge bridge, string webMessageAsJson)
        {
            try
            {
                var map = Ser.Deserialize<Dictionary<string, object>>(webMessageAsJson);
                if (map == null || !map.ContainsKey("method")) return;
                long id = map.ContainsKey("id") && map["id"] != null ? Convert.ToInt64(map["id"]) : 0;
                var method = map["method"] as string ?? "";
                object[] args = new object[0];
                if (map.ContainsKey("args") && map["args"] is ArrayList list) args = list.ToArray();
                bridge.Dispatch(source, id, method, args);
            }
            catch (Exception ex)
            {
                Log.Warn("消息解析失败", ex);
            }
        }
    }
}
