#import <Cocoa/Cocoa.h>

// Canonical source for Plugins/macOS/WallpaperMacOS.bundle.
// Build universal (x86_64 + arm64) bundle targeting macOS 12.0+ (matching Unity 6 LSMinimumSystemVersion):
//   clang++ -fobjc-arc -x objective-c++ -arch x86_64 -arch arm64 \
//           -mmacosx-version-min=12.0 -bundle -framework Cocoa -framework CoreGraphics \
//           -O2 -o WallpaperMacOS.bundle/Contents/MacOS/WallpaperMacOS WallpaperMacOS.mm

// 缓存原始状态
static NSWindow *_cachedWindow = nil;
static NSWindowLevel _origLevel;
static NSWindowStyleMask _origStyleMask;
static NSRect _origFrame;
static NSWindowCollectionBehavior _origBehavior;
static BOOL _origIgnoresMouseEvents;
static BOOL _isAttached = NO;

// Workspace sleep / session visibility state
static BOOL _observersInstalled = NO;
static BOOL _isScreenAsleep = NO;
static BOOL _isSessionInactive = NO;
static id _screenSleepObserver = nil;
static id _screenWakeObserver = nil;
static id _sessionResignObserver = nil;
static id _sessionBecomeObserver = nil;

static NSWindow *FindUnityWindow() {
    NSApplication *app = [NSApplication sharedApplication];
    NSWindow *window = [app mainWindow];
    if (window) return window;

    window = [app keyWindow];
    if (window) return window;

    for (NSWindow *candidate in [app windows]) {
        if ([candidate isVisible]) return candidate;
    }

    return nil;
}

static void EnsureWorkspaceObserversInstalled() {
    if (_observersInstalled || ![NSThread isMainThread]) return;
    NSNotificationCenter *wsCenter = [[NSWorkspace sharedWorkspace] notificationCenter];
    if (!wsCenter) return;

    _screenSleepObserver = [wsCenter addObserverForName:NSWorkspaceScreensDidSleepNotification
                                                 object:nil
                                                  queue:[NSOperationQueue mainQueue]
                                             usingBlock:^(NSNotification *note) {
                                                 (void)note;
                                                 _isScreenAsleep = YES;
                                             }];
    _screenWakeObserver = [wsCenter addObserverForName:NSWorkspaceScreensDidWakeNotification
                                                object:nil
                                                 queue:[NSOperationQueue mainQueue]
                                            usingBlock:^(NSNotification *note) {
                                                (void)note;
                                                _isScreenAsleep = NO;
                                            }];
    _sessionResignObserver = [wsCenter addObserverForName:NSWorkspaceSessionDidResignActiveNotification
                                                   object:nil
                                                    queue:[NSOperationQueue mainQueue]
                                               usingBlock:^(NSNotification *note) {
                                                   (void)note;
                                                   _isSessionInactive = YES;
                                               }];
    _sessionBecomeObserver = [wsCenter addObserverForName:NSWorkspaceSessionDidBecomeActiveNotification
                                                   object:nil
                                                    queue:[NSOperationQueue mainQueue]
                                               usingBlock:^(NSNotification *note) {
                                                   (void)note;
                                                   _isSessionInactive = NO;
                                               }];
    _observersInstalled = YES;
}

extern "C" {

BOOL WallpaperMac_Attach() {
    @autoreleasepool {
        // 防线①：AppKit 窗口 API 只能在主线程调用，否则行为未定义
        if (![NSThread isMainThread]) {
            NSLog(@"[WallpaperMacOS] Attach ignored: not on main thread");
            return NO;
        }

        if (_isAttached) return YES;

        NSWindow *window = FindUnityWindow();
        if (!window) return NO;

        // 防线②：窗口处于原生全屏 Space 时，修改 styleMask/collectionBehavior 会抛
        // NSInternalInconsistencyException。此处直接拒绝，由 C# 侧先切窗口化再重试。
        if ((window.styleMask & NSWindowStyleMaskFullScreen) != 0) {
            NSLog(@"[WallpaperMacOS] Attach refused: window is in a native fullscreen space");
            return NO;
        }

        NSScreen *screen = [window screen] ?: [NSScreen mainScreen];
        if (!screen) return NO;

        EnsureWorkspaceObserversInstalled();

        // 备份原始状态（纯 getter，不会抛）
        _cachedWindow = window;
        _origLevel = window.level;
        _origStyleMask = window.styleMask;
        _origFrame = window.frame;
        _origBehavior = window.collectionBehavior;
        _origIgnoresMouseEvents = [window ignoresMouseEvents];

        // 防线③：即便前置检查通过，仍用 @try/@catch 兜住任何 AppKit 异常，
        // 保证 NSException 永不逃逸出 C 边界（否则触发 uncaught → abort，进程闪退）。
        @try {
            // 设置为桌面图标上方、普通窗口下方，既像壁纸又能接收 Unity UI 点击
            NSWindowLevel wallpaperLevel =
                (NSWindowLevel)(CGWindowLevelForKey(kCGDesktopIconWindowLevelKey) + 1);
            [window setLevel:wallpaperLevel];
            [window setStyleMask:NSWindowStyleMaskBorderless];
            [window setCollectionBehavior:
                NSWindowCollectionBehaviorCanJoinAllSpaces |
                NSWindowCollectionBehaviorStationary |
                NSWindowCollectionBehaviorIgnoresCycle];

            // 全屏铺满当前显示器
            [window setFrame:screen.frame display:YES];

            // 保持可交互，IdleMode UI 需要像 Windows 壁纸模式一样可点击
            [window setIgnoresMouseEvents:NO];

            _isAttached = YES;
            return YES;
        }
        @catch (NSException *ex) {
            NSLog(@"[WallpaperMacOS] Attach raised %@: %@", ex.name, ex.reason);
            // 尽力回滚已改字段，避免窗口停在半坏状态
            @try {
                [window setLevel:_origLevel];
                [window setStyleMask:_origStyleMask];
                [window setCollectionBehavior:_origBehavior];
                [window setFrame:_origFrame display:YES];
                [window setIgnoresMouseEvents:_origIgnoresMouseEvents];
            }
            @catch (NSException *ignored) {}
            _cachedWindow = nil;
            _isAttached = NO;
            return NO;
        }
    }
}

void WallpaperMac_Detach() {
    @autoreleasepool {
        if (![NSThread isMainThread]) {
            NSLog(@"[WallpaperMacOS] Detach ignored: not on main thread");
            return;
        }

        if (!_isAttached) return;

        NSWindow *window = _cachedWindow;
        if (!window) {
            _isAttached = NO;
            _cachedWindow = nil;
            return;
        }

        @try {
            [window setLevel:_origLevel];
            // 防线④：恢复 styleMask 时滤掉 fullScreen 位——原生全屏由 Unity 侧的
            // Screen API 负责重建，原生层绝不写回 fullScreen 位（否则同样触发 NSException）。
            [window setStyleMask:(_origStyleMask & ~NSWindowStyleMaskFullScreen)];
            [window setFrame:_origFrame display:YES];
            [window setCollectionBehavior:_origBehavior];
            [window setIgnoresMouseEvents:_origIgnoresMouseEvents];
        }
        @catch (NSException *ex) {
            NSLog(@"[WallpaperMacOS] Detach raised %@: %@", ex.name, ex.reason);
        }
        @finally {
            _isAttached = NO;
            _cachedWindow = nil;
        }
    }
}

BOOL WallpaperMac_IsAttached() {
    return _isAttached;
}

// 窗口是否处于原生全屏 Space（styleMask 含 fullScreen 位）。
// C# 侧在 attach 前切窗口化后轮询此值，确认过渡完成再执行 attach。
BOOL WallpaperMac_IsWindowFullScreen() {
    @autoreleasepool {
        NSWindow *window = _cachedWindow ?: FindUnityWindow();
        if (!window) return NO;
        return (window.styleMask & NSWindowStyleMaskFullScreen) != 0 ? YES : NO;
    }
}

// Authoritative macOS occlusion query via NSWindow.occlusionState.
// Returns: 0 = visible, 1 = fully occluded, -1 = unavailable/uncertain (fail-open visible).
int WallpaperMac_GetOcclusionState() {
    @autoreleasepool {
        if (![NSThread isMainThread]) return -1;
        EnsureWorkspaceObserversInstalled();
        NSWindow *window = _cachedWindow ?: FindUnityWindow();
        if (!window) return -1;
        NSWindowOcclusionState state = [window occlusionState];
        return (state & NSWindowOcclusionStateVisible) != 0 ? 0 : 1;
    }
}

BOOL WallpaperMac_IsScreenAsleep() {
    if ([NSThread isMainThread]) {
        EnsureWorkspaceObserversInstalled();
    }
    return _isScreenAsleep;
}

BOOL WallpaperMac_IsSessionInactive() {
    if ([NSThread isMainThread]) {
        EnsureWorkspaceObserversInstalled();
    }
    return _isSessionInactive;
}

BOOL WallpaperMac_IsMiniaturized() {
    @autoreleasepool {
        if (![NSThread isMainThread]) return NO;
        NSWindow *window = _cachedWindow ?: FindUnityWindow();
        if (!window) return NO;
        return [window isMiniaturized] ? YES : NO;
    }
}

}
