#include "stdafx.h"
#include "WeaselTrayIcon.h"
#include <atlstr.h>

// nasty
#include <resource.h>

static UINT mode_icon[] = {IDI_ZH, IDI_ZH, IDI_EN, IDI_RELOAD};
static const WCHAR* mode_label[] = {NULL, /*L"中文"*/ NULL, /*L"西文"*/ NULL,
                                    L"Under maintenance"};

WeaselTrayIcon::WeaselTrayIcon(weasel::UI& ui)
    : m_style(ui.style()),
      m_status(ui.status()),
      m_mode(INITIAL),
      m_schema_zhung_icon(),
      m_schema_ascii_icon(),
      m_disabled(false) {}

namespace {

// 右键菜单屏蔽名单：把不想显示的菜单项 ID 加在这里即可（须与 .rc / SetupMenuHandlers 同步）。
const UINT kRemovedTrayMenuIds[] = {
    ID_WEASELTRAY_DICT_MANAGEMENT,  // 40010 用户词典管理
    ID_WEASELTRAY_SYNC,             // 40012 用户资料同步
    ID_WEASELTRAY_WIKI,             // 40009 帮助文档
    ID_WEASELTRAY_FORUM,            // 40004 参加讨论
    ID_WEASELTRAY_CHECKUPDATE       // 40003 检查新版本
};

bool IsRemovedTrayMenuId(UINT id) {
  for (UINT removed : kRemovedTrayMenuIds) {
    if (id == removed)
      return true;
  }
  return false;
}

// 清理删项后留下的首、尾或连续分隔线，避免菜单出现空分隔或双分隔。
void RemoveOrphanSeparators(HMENU hMenu) {
  bool changed = true;
  while (changed) {
    changed = false;
    int count = GetMenuItemCount(hMenu);
    for (int i = 0; i < count; ++i) {
      MENUITEMINFO mii = {};
      mii.cbSize = sizeof(mii);
      mii.fMask = MIIM_FTYPE;
      if (!GetMenuItemInfo(hMenu, i, TRUE, &mii) || !(mii.fType & MFT_SEPARATOR))
        continue;
      bool atEdge = (i == 0 || i == count - 1);
      MENUITEMINFO prev = {};
      prev.cbSize = sizeof(prev);
      prev.fMask = MIIM_FTYPE;
      bool prevIsSep =
          (i > 0 && GetMenuItemInfo(hMenu, i - 1, TRUE, &prev) &&
           (prev.fType & MFT_SEPARATOR));
      if (atEdge || prevIsSep) {
        RemoveMenu(hMenu, i, MF_BYPOSITION);
        changed = true;
        break;
      }
    }
  }
}

}  // namespace

void WeaselTrayIcon::CustomizeMenu(HMENU hMenu) {
  if (!hMenu)
    return;
  // 服务端调用方传的是子菜单；若外部传入根菜单，也能定位到实际 POPUP 子菜单。
  HMENU target = GetSubMenu(hMenu, 0);
  if (!target)
    target = hMenu;
  // 从后往前按位置删，避免前面删掉一项后索引前移。
  for (int i = GetMenuItemCount(target) - 1; i >= 0; --i) {
    UINT id = GetMenuItemID(target, i);
    if (id != (UINT)-1 && IsRemovedTrayMenuId(id))
      RemoveMenu(target, i, MF_BYPOSITION);
  }
  RemoveOrphanSeparators(target);
}

BOOL WeaselTrayIcon::Create(HWND hTargetWnd) {
  HMODULE hModule = GetModuleHandle(NULL);
  CIcon icon;
  icon.LoadIconW(IDI_ZH);
  BOOL bRet =
      CSystemTray::Create(hModule, NULL, WM_WEASEL_TRAY_NOTIFY,
                          get_weasel_ime_name().c_str(), icon, IDR_MENU_POPUP);
  if (hTargetWnd) {
    SetTargetWnd(hTargetWnd);
  }
  if (!m_style.display_tray_icon) {
    RemoveIcon();
  } else {
    AddIcon();
  }
  return bRet;
}

void WeaselTrayIcon::RequestRefresh() {
  std::lock_guard<std::mutex> lock(m_state_mutex);
  if (!m_refresh_enabled) {
    return;
  }
  m_pending_state = WeaselTrayIconState::From(m_style, m_status);
  if (m_refresh_pending) {
    return;
  }
  m_refresh_pending = true;
  if (!::PostMessage(GetTargetWnd(), WM_WEASEL_SERVICE_NOTIFY, 0, 0)) {
    m_refresh_pending = false;
  }
}

void WeaselTrayIcon::ApplyRefresh() {
  WeaselTrayIconState state;
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    if (!m_refresh_pending || !m_refresh_enabled) {
      return;
    }
    state = m_pending_state;
    m_refresh_pending = false;
    m_refresh_in_progress = true;
  }
  Refresh(state);
  {
    std::lock_guard<std::mutex> lock(m_state_mutex);
    m_refresh_in_progress = false;
  }
  m_state_cv.notify_all();
}

void WeaselTrayIcon::DisableRefresh() {
  std::unique_lock<std::mutex> lock(m_state_mutex);
  m_refresh_enabled = false;
  m_refresh_pending = false;
  m_state_cv.wait(lock, [this] { return !m_refresh_in_progress; });
}

void WeaselTrayIcon::Refresh(const WeaselTrayIconState& state) {
  if (!state.display_tray_icon &&
      !state.disabled)  // display notification when deploying
  {
    if (m_mode != INITIAL) {
      RemoveIcon();
      m_mode = INITIAL;
    }
    m_disabled = false;
    return;
  }
  WeaselTrayMode mode = state.disabled     ? DISABLED
                        : state.ascii_mode ? ASCII
                                           : ZHUNG;
  /* change icon, when
          1,mode changed
          2,icon changed
          3,both m_schema_zhung_icon and state.current_zhung_icon empty(for
     initialize) 4,both m_schema_ascii_icon and state.current_ascii_icon
     empty(for initialize)
  */
  if (mode != m_mode || m_schema_zhung_icon != state.current_zhung_icon ||
      (m_schema_zhung_icon.empty() && state.current_zhung_icon.empty()) ||
      m_schema_ascii_icon != state.current_ascii_icon ||
      (m_schema_ascii_icon.empty() && state.current_ascii_icon.empty())) {
    ShowIcon();
    m_mode = mode;
    m_schema_zhung_icon = state.current_zhung_icon;
    m_schema_ascii_icon = state.current_ascii_icon;
    if (mode == ASCII) {
      if (m_schema_ascii_icon.empty())
        SetIcon(mode_icon[mode]);
      else
        SetIcon(m_schema_ascii_icon.c_str());
    } else if (mode == ZHUNG) {
      if (m_schema_zhung_icon.empty())
        SetIcon(mode_icon[mode]);
      else
        SetIcon(m_schema_zhung_icon.c_str());
    } else
      SetIcon(mode_icon[mode]);

    if (mode_label[mode] && m_disabled == false) {
      CString info;
      info.LoadStringW(IDS_STR_UNDER_MAINTENANCE);
      ShowBalloon(info, get_weasel_ime_name().c_str());
      m_disabled = true;
    }
    if (m_mode != DISABLED)
      m_disabled = false;
  } else if (!Visible()) {
    ShowIcon();
  }
}
