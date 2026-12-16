#import <Foundation/Foundation.h>
#import <ImageIO/ImageIO.h>
#import <UIKit/UIKit.h>
#import <PhotosUI/PhotosUI.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#include <math.h>
#include <stdlib.h>

// Permission-free iOS system photo picker (PHPickerViewController, iOS 14+) for ZeroEngine.Feedback.
// Copies or normalizes selected photos into the caller-provided managed staging directory
// (transcoding HEIC/non-JPEG/PNG and normalizing EXIF orientation so Texture2D.LoadImage displays upright).
// Delivers paths joined by ASCII 0x1E (RS) via an IL2CPP-safe static callback pointer on the main queue.

typedef void (*ZEFeedbackIosPickCallback)(int requestId, const char *joinedPathsUtf8);

static const CGFloat kMaxNormalizedDimension = 2560.0;
static const CGFloat kNormalizedJpegQuality = 0.90;

static UIViewController *FindTopViewController(void) {
    UIWindow *targetWindow = nil;
    UIApplication *app = [UIApplication sharedApplication];

    for (UIScene *scene in app.connectedScenes) {
        if (scene.activationState != UISceneActivationStateForegroundActive) {
            continue;
        }
        if (![scene isKindOfClass:[UIWindowScene class]]) {
            continue;
        }
        UIWindowScene *windowScene = (UIWindowScene *)scene;
        for (UIWindow *window in windowScene.windows) {
            if (window.isKeyWindow) {
                targetWindow = window;
                break;
            }
        }
        if (!targetWindow && windowScene.windows.count > 0) {
            targetWindow = windowScene.windows.firstObject;
        }
        if (targetWindow) {
            break;
        }
    }

    if (!targetWindow) {
        for (UIScene *scene in app.connectedScenes) {
            if (![scene isKindOfClass:[UIWindowScene class]]) {
                continue;
            }
            UIWindowScene *windowScene = (UIWindowScene *)scene;
            if (windowScene.windows.count > 0) {
                targetWindow = windowScene.windows.firstObject;
                break;
            }
        }
    }

    UIViewController *controller = targetWindow.rootViewController;
    while (controller.presentedViewController != nil) {
        if (controller.presentedViewController.isBeingDismissed) {
            return nil;
        }
        controller = controller.presentedViewController;
    }
    return controller;
}

static NSString *BuildUniqueDestinationPath(NSString *outputDir, NSString *extension) {
    NSString *uuid = [[NSUUID UUID].UUIDString stringByReplacingOccurrencesOfString:@"-" withString:@""];
    NSString *shortId = uuid.length >= 12 ? [uuid substringToIndex:12].lowercaseString : uuid.lowercaseString;
    long long epochMs = (long long)([[NSDate date] timeIntervalSince1970] * 1000.0);
    NSString *fileName = [NSString stringWithFormat:@"pick_%lld_%@.%@", epochMs, shortId, extension];
    return [outputDir stringByAppendingPathComponent:fileName];
}

static BOOL NeedsOrientationNormalization(NSURL *sourceUrl) {
    CGImageSourceRef source = CGImageSourceCreateWithURL((__bridge CFURLRef)sourceUrl, NULL);
    if (!source) {
        return NO;
    }
    BOOL needsNormalization = NO;
    CFDictionaryRef props = CGImageSourceCopyPropertiesAtIndex(source, 0, NULL);
    if (props) {
        CFTypeRef rawOrientation = CFDictionaryGetValue(props, kCGImagePropertyOrientation);
        if (rawOrientation && CFGetTypeID(rawOrientation) == CFNumberGetTypeID()) {
            int orientation = 1;
            if (CFNumberGetValue((CFNumberRef)rawOrientation, kCFNumberIntType, &orientation)) {
                needsNormalization = (orientation != 1);
            }
        }
        CFRelease(props);
    }
    CFRelease(source);
    return needsNormalization;
}

static UIImage *DecodeDownscaledUprightImage(NSURL *sourceUrl, CGFloat maxDimension) {
    NSDictionary *sourceOpts = @{ (__bridge NSString *)kCGImageSourceShouldCache : @NO };
    CGImageSourceRef source = CGImageSourceCreateWithURL((__bridge CFURLRef)sourceUrl, (__bridge CFDictionaryRef)sourceOpts);
    if (!source) {
        return nil;
    }
    NSDictionary *thumbOpts = @{
        (__bridge NSString *)kCGImageSourceCreateThumbnailFromImageAlways : @YES,
        (__bridge NSString *)kCGImageSourceCreateThumbnailWithTransform : @YES,
        (__bridge NSString *)kCGImageSourceShouldCacheImmediately : @YES,
        (__bridge NSString *)kCGImageSourceThumbnailMaxPixelSize : @((NSInteger)llround(maxDimension))
    };
    CGImageRef cgImage = CGImageSourceCreateThumbnailAtIndex(source, 0, (__bridge CFDictionaryRef)thumbOpts);
    CFRelease(source);
    if (!cgImage) {
        return nil;
    }
    UIImage *image = [UIImage imageWithCGImage:cgImage scale:1.0 orientation:UIImageOrientationUp];
    CGImageRelease(cgImage);
    return image;
}

static NSString *StagePickedFile(NSURL *sourceUrl, NSString *outputDir, long long maxFileBytes) {
    if (!sourceUrl || outputDir.length == 0 || maxFileBytes <= 0) {
        return nil;
    }

    NSFileManager *fm = [NSFileManager defaultManager];
    NSError *dirError = nil;
    if (![fm createDirectoryAtPath:outputDir withIntermediateDirectories:YES attributes:nil error:&dirError]) {
        return nil;
    }

    NSString *ext = sourceUrl.pathExtension.lowercaseString ?: @"";
    BOOL isPng = [ext isEqualToString:@"png"];

    NSNumber *sizeNumber = nil;
    [sourceUrl getResourceValue:&sizeNumber forKey:NSURLFileSizeKey error:nil];
    long long sourceBytes = sizeNumber ? sizeNumber.longLongValue : 0;

    // Only direct-copy upright PNGs without EXIF orientation; always normalize JPEGs/HEICs via
    // ImageIO + UIImageJPEGRepresentation to strip GPS/camera EXIF metadata and enforce pixel bounds.
    if (isPng && sourceBytes > 0 && sourceBytes <= maxFileBytes && !NeedsOrientationNormalization(sourceUrl)) {
        NSString *dstPath = BuildUniqueDestinationPath(outputDir, @"png");
        NSError *copyError = nil;
        if ([fm copyItemAtURL:sourceUrl toURL:[NSURL fileURLWithPath:dstPath] error:&copyError]) {
            return dstPath;
        }
        [fm removeItemAtPath:dstPath error:nil];
    }

    UIImage *normalized = DecodeDownscaledUprightImage(sourceUrl, kMaxNormalizedDimension);
    if (!normalized) {
        return nil;
    }

    NSData *jpegData = UIImageJPEGRepresentation(normalized, kNormalizedJpegQuality);
    if (!jpegData || jpegData.length == 0 || (long long)jpegData.length > maxFileBytes) {
        return nil;
    }

    NSString *dstPath = BuildUniqueDestinationPath(outputDir, @"jpg");
    NSError *writeError = nil;
    if (![jpegData writeToFile:dstPath options:NSDataWritingAtomic error:&writeError]) {
        [fm removeItemAtPath:dstPath error:nil];
        return nil;
    }

    return dstPath;
}

API_AVAILABLE(ios(14.0))
@interface ZEFeedbackPhotoPickerDelegate : NSObject <PHPickerViewControllerDelegate, UIAdaptivePresentationControllerDelegate>
@property (nonatomic, assign) int requestId;
@property (nonatomic, assign) int maxCount;
@property (nonatomic, assign) long long maxFileBytes;
@property (nonatomic, copy) NSString *outputDir;
@property (nonatomic, assign) ZEFeedbackIosPickCallback callback;
@property (nonatomic, assign) BOOL completedOnce;
- (void)finishWithJoinedPaths:(NSString *)joinedPaths;
@end

static id g_activeIosPickerDelegate = nil;

API_AVAILABLE(ios(14.0))
@implementation ZEFeedbackPhotoPickerDelegate

- (void)finishWithJoinedPaths:(NSString *)joinedPaths {
    dispatch_block_t deliver = ^{
        if (self.completedOnce) {
            return;
        }
        self.completedOnce = YES;
        ZEFeedbackIosPickCallback cb = self.callback;
        int reqId = self.requestId;
        self.callback = NULL;
        if (g_activeIosPickerDelegate == self) {
            g_activeIosPickerDelegate = nil;
        }
        if (cb) {
            const char *utf8 = joinedPaths ? [joinedPaths UTF8String] : "";
            cb(reqId, utf8 ? utf8 : "");
        }
    };

    if ([NSThread isMainThread]) {
        deliver();
    } else {
        dispatch_async(dispatch_get_main_queue(), deliver);
    }
}

- (void)presentationControllerDidDismiss:(UIPresentationController *)presentationController {
    (void)presentationController;
    [self finishWithJoinedPaths:@""];
}

- (void)picker:(PHPickerViewController *)picker didFinishPicking:(NSArray<PHPickerResult *> *)results {
    [picker dismissViewControllerAnimated:YES completion:nil];

    NSUInteger count = results ? MIN(results.count, (NSUInteger)MAX(0, self.maxCount)) : 0;
    if (count == 0) {
        [self finishWithJoinedPaths:@""];
        return;
    }

    NSMutableArray *orderedSlots = [NSMutableArray arrayWithCapacity:count];
    for (NSUInteger i = 0; i < count; i++) {
        [orderedSlots addObject:[NSNull null]];
    }

    dispatch_group_t group = dispatch_group_create();
    NSString *outputDir = [self.outputDir copy];
    long long maxFileBytes = self.maxFileBytes;
    NSString *typeId = UTTypeImage.identifier;

    for (NSUInteger i = 0; i < count; i++) {
        NSItemProvider *provider = results[i].itemProvider;
        if (!provider || ![provider hasItemConformingToTypeIdentifier:typeId]) {
            continue;
        }
        dispatch_group_enter(group);
        [provider loadFileRepresentationForTypeIdentifier:typeId completionHandler:^(NSURL *url, NSError *error) {
            @autoreleasepool {
                if (url && !error) {
                    NSString *staged = StagePickedFile(url, outputDir, maxFileBytes);
                    if (staged.length > 0) {
                        @synchronized (orderedSlots) {
                            orderedSlots[i] = staged;
                        }
                    }
                }
                dispatch_group_leave(group);
            }
        }];
    }

    dispatch_group_notify(group, dispatch_get_main_queue(), ^{
        NSMutableArray<NSString *> *paths = [NSMutableArray arrayWithCapacity:count];
        @synchronized (orderedSlots) {
            for (id item in orderedSlots) {
                if ([item isKindOfClass:[NSString class]] && ((NSString *)item).length > 0) {
                    [paths addObject:(NSString *)item];
                }
            }
        }
        if (self.completedOnce) {
            NSFileManager *fm = [NSFileManager defaultManager];
            for (NSString *orphanPath in paths) {
                [fm removeItemAtPath:orphanPath error:nil];
            }
            return;
        }
        [self finishWithJoinedPaths:[paths componentsJoinedByString:@"\x1e"]];
    });
}

@end

extern "C" {

int ZEFeedbackIos_IsAvailable(void) {
    if (@available(iOS 14.0, *)) {
        return 1;
    }
    return 0;
}

void ZEFeedbackIos_OpenPhotoPicker(
    int requestId,
    int maxCount,
    const char *outputDirUtf8,
    long long maxFileBytes,
    ZEFeedbackIosPickCallback callback) {
    if (!callback) {
        return;
    }

    NSString *outputDir = (outputDirUtf8 && outputDirUtf8[0] != '\0')
        ? [NSString stringWithUTF8String:outputDirUtf8]
        : nil;

    dispatch_async(dispatch_get_main_queue(), ^{
        @autoreleasepool {
            if (@available(iOS 14.0, *)) {
                if (maxCount <= 0 || outputDir.length == 0 || maxFileBytes <= 0) {
                    callback(requestId, "");
                    return;
                }

#if __has_feature(objc_exceptions)
                @try {
#endif
                    if ([g_activeIosPickerDelegate isKindOfClass:[ZEFeedbackPhotoPickerDelegate class]]) {
                        [(ZEFeedbackPhotoPickerDelegate *)g_activeIosPickerDelegate finishWithJoinedPaths:@""];
                    }

                    UIViewController *presenter = FindTopViewController();
                    if (!presenter || presenter.presentedViewController != nil) {
                        callback(requestId, "");
                        return;
                    }

                    PHPickerConfiguration *config = [[PHPickerConfiguration alloc] init];
                    config.filter = [PHPickerFilter imagesFilter];
                    config.selectionLimit = (NSInteger)maxCount;
                    config.preferredAssetRepresentationMode = PHPickerConfigurationAssetRepresentationModeCompatible;

                    ZEFeedbackPhotoPickerDelegate *delegate = [[ZEFeedbackPhotoPickerDelegate alloc] init];
                    delegate.requestId = requestId;
                    delegate.maxCount = maxCount;
                    delegate.maxFileBytes = maxFileBytes;
                    delegate.outputDir = outputDir;
                    delegate.callback = callback;
                    g_activeIosPickerDelegate = delegate;

                    PHPickerViewController *picker = [[PHPickerViewController alloc] initWithConfiguration:config];
                    picker.delegate = delegate;
                    picker.presentationController.delegate = delegate;
                    [presenter presentViewController:picker animated:YES completion:nil];
#if __has_feature(objc_exceptions)
                }
                @catch (NSException *exception) {
                    NSLog(@"[ZeroEngine.Feedback] iOS photo picker raised %@: %@", exception.name, exception.reason);
                    if ([g_activeIosPickerDelegate isKindOfClass:[ZEFeedbackPhotoPickerDelegate class]]) {
                        [(ZEFeedbackPhotoPickerDelegate *)g_activeIosPickerDelegate finishWithJoinedPaths:@""];
                    } else {
                        callback(requestId, "");
                    }
                }
#endif
            } else {
                callback(requestId, "");
            }
        }
    });
}

}
