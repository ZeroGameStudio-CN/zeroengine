#import <AppKit/AppKit.h>
#if __has_include(<UniformTypeIdentifiers/UniformTypeIdentifiers.h>)
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#endif
#include <stdlib.h>
#include <string.h>

// Canonical macOS native image picker source for ZeroEngine.Feedback.
// Built as a universal (arm64 + x86_64) bundle at:
//   Plugins/macOS/ZEFeedbackMacPicker.bundle/Contents/MacOS/ZEFeedbackMacPicker
// Build command (macOS / Xcode CLT):
//   clang++ -fobjc-arc -x objective-c++ -std=c++17 -arch x86_64 -arch arm64 \
//           -mmacosx-version-min=11.0 -bundle \
//           -framework AppKit -framework UniformTypeIdentifiers \
//           -o ZEFeedbackMacPicker ZEFeedbackMacPicker.mm
//
// Wire protocol:
//   - Returns a heap-allocated UTF-8 C string of file paths joined by ASCII 0x1E (RS).
//   - Returns an empty string on cancel, invalid call, or handled AppKit exception.
//   - Caller must always release non-null pointers via ZEFeedbackMac_FreeString.

static char *CopyUtf8String(NSString *value) {
    const char *utf8 = value ? [value UTF8String] : "";
    if (!utf8) {
        utf8 = "";
    }
    return strdup(utf8);
}

static NSString *JoinSelectedUrls(NSArray<NSURL *> *urls, int maxCount) {
    if (!urls || urls.count == 0 || maxCount <= 0) {
        return @"";
    }

    NSMutableArray<NSString *> *paths = [NSMutableArray arrayWithCapacity:(NSUInteger)maxCount];
    for (NSURL *url in urls) {
        if ((int)paths.count >= maxCount) {
            break;
        }
        if (!url || !url.isFileURL) {
            continue;
        }
        NSString *path = url.path;
        if (path.length == 0) {
            continue;
        }
        [paths addObject:path];
    }

    return [paths componentsJoinedByString:@"\x1e"];
}

extern "C" {

char *ZEFeedbackMac_OpenImagePanel(int maxCount, const char *titleUtf8) {
    @autoreleasepool {
        if (maxCount <= 0 || ![NSThread isMainThread]) {
            return CopyUtf8String(@"");
        }

        NSApplication *app = [NSApplication sharedApplication];
        NSWindow *previousWindow = app.keyWindow ?: app.mainWindow;

        @try {
            NSOpenPanel *panel = [NSOpenPanel openPanel];
            panel.canChooseFiles = YES;
            panel.canChooseDirectories = NO;
            panel.resolvesAliases = YES;
            panel.allowsMultipleSelection = (maxCount > 1);
            panel.canCreateDirectories = NO;

            if (titleUtf8 && titleUtf8[0] != '\0') {
                NSString *title = [NSString stringWithUTF8String:titleUtf8];
                if (title.length > 0) {
                    panel.message = title;
                }
            }

            if (@available(macOS 11.0, *)) {
                panel.allowedContentTypes = @[ UTTypePNG, UTTypeJPEG ];
            } else {
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
                panel.allowedFileTypes = @[ @"png", @"jpg", @"jpeg" ];
#pragma clang diagnostic pop
            }

            [app activateIgnoringOtherApps:YES];
            NSModalResponse response = [panel runModal];
            NSString *joined = (response == NSModalResponseOK)
                ? JoinSelectedUrls(panel.URLs, maxCount)
                : @"";
            return CopyUtf8String(joined);
        }
        @catch (NSException *exception) {
            NSLog(@"[ZeroEngine.Feedback] macOS image picker raised %@: %@", exception.name, exception.reason);
            return CopyUtf8String(@"");
        }
        @finally {
            if (previousWindow && previousWindow.isVisible) {
                [previousWindow makeKeyAndOrderFront:nil];
            }
        }
    }
}

void ZEFeedbackMac_FreeString(char *ptr) {
    if (ptr) {
        free(ptr);
    }
}

}
