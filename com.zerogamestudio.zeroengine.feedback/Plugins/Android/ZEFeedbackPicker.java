package com.zerogamestudio.zeroengine.feedback;

import android.app.Activity;
import android.app.Fragment;
import android.app.FragmentManager;
import android.content.ClipData;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Matrix;
import android.media.ExifInterface;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.ext.SdkExtensions;
import android.provider.MediaStore;

import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Permission-free Android image picker for ZeroEngine.Feedback.
 * Prefers the system Photo Picker (ACTION_PICK_IMAGES on Android 13+ / R-extension 2+)
 * and falls back cleanly to ACTION_OPEN_DOCUMENT / ACTION_GET_CONTENT on older Android
 * or ROMs without the Photo Picker activity. Copies or EXIF-normalizes selected content URIs
 * into the managed staging directory on a background daemon thread so the UI thread never blocks.
 */
public final class ZEFeedbackPicker {
    private static final String FRAGMENT_TAG = "ZEFeedbackPickerFragment";
    private static final String ARG_REQUEST_ID = "ze_feedback_request_id";
    private static final String ACTION_PICK_IMAGES = "android.provider.action.PICK_IMAGES";
    private static final String EXTRA_PICK_IMAGES_MAX = "android.provider.extra.PICK_IMAGES_MAX";
    private static final String PATH_RECORD_SEPARATOR = "\u001e";
    private static final int REQUEST_CODE_PICK_IMAGES = 0x5A45;
    private static final int MAX_NORMALIZED_DIMENSION = 2560;
    private static final int NORMALIZED_JPEG_QUALITY = 90;
    private static final int COPY_BUFFER_BYTES = 16384;

    private static final Object LOCK = new Object();
    private static PendingRequest sPendingRequest;

    public interface Callback {
        void onPickCompleted(int requestId, String joinedPaths);
    }

    private static final class PendingRequest {
        final int requestId;
        final int maxCount;
        final String outputDir;
        final long maxFileBytes;
        final Callback callback;
        final AtomicBoolean completed = new AtomicBoolean(false);
        volatile boolean launched;
        volatile boolean copying;

        PendingRequest(int requestId, int maxCount, String outputDir, long maxFileBytes, Callback callback) {
            this.requestId = requestId;
            this.maxCount = maxCount;
            this.outputDir = outputDir;
            this.maxFileBytes = maxFileBytes;
            this.callback = callback;
        }

        void deliverOnce(String joinedPaths) {
            if (!completed.compareAndSet(false, true)) {
                return;
            }
            synchronized (LOCK) {
                if (sPendingRequest == this) {
                    sPendingRequest = null;
                }
            }
            if (callback != null) {
                callback.onPickCompleted(requestId, joinedPaths != null ? joinedPaths : "");
            }
        }
    }

    private ZEFeedbackPicker() {
    }

    public static void openImagePicker(
            final Activity activity,
            final int requestId,
            final int maxCount,
            final String outputDir,
            final long maxFileBytes,
            final Callback callback) {
        if (callback == null) {
            return;
        }
        if (activity == null || maxCount <= 0 || outputDir == null || outputDir.isEmpty() || maxFileBytes <= 0L) {
            callback.onPickCompleted(requestId, "");
            return;
        }

        final PendingRequest request = new PendingRequest(requestId, maxCount, outputDir, maxFileBytes, callback);
        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                if (activity.isFinishing() || activity.isDestroyed()) {
                    request.deliverOnce("");
                    return;
                }

                PendingRequest previous;
                synchronized (LOCK) {
                    previous = sPendingRequest;
                    sPendingRequest = request;
                }
                if (previous != null) {
                    previous.deliverOnce("");
                }

                try {
                    FragmentManager fm = activity.getFragmentManager();
                    Fragment existing = fm.findFragmentByTag(FRAGMENT_TAG);
                    if (existing != null) {
                        fm.beginTransaction().remove(existing).commitAllowingStateLoss();
                        fm.executePendingTransactions();
                    }
                    PickerFragment fragment = new PickerFragment();
                    Bundle args = new Bundle();
                    args.putInt(ARG_REQUEST_ID, requestId);
                    fragment.setArguments(args);
                    fm.beginTransaction().add(fragment, FRAGMENT_TAG).commitAllowingStateLoss();
                } catch (Throwable t) {
                    request.deliverOnce("");
                }
            }
        });
    }

    @SuppressWarnings("deprecation")
    public static final class PickerFragment extends Fragment {
        private int boundRequestId = -1;

        public PickerFragment() {
        }

        private PendingRequest getOwnedRequest() {
            int reqId = boundRequestId;
            if (reqId < 0) {
                Bundle args = getArguments();
                if (args != null) {
                    reqId = args.getInt(ARG_REQUEST_ID, -1);
                    boundRequestId = reqId;
                }
            }
            if (reqId < 0) {
                return null;
            }
            synchronized (LOCK) {
                return (sPendingRequest != null && sPendingRequest.requestId == reqId)
                        ? sPendingRequest
                        : null;
            }
        }

        @Override
        public void onCreate(Bundle savedInstanceState) {
            super.onCreate(savedInstanceState);
            Bundle args = getArguments();
            if (args != null) {
                boundRequestId = args.getInt(ARG_REQUEST_ID, -1);
            }
            setRetainInstance(true);
            launchIfNeeded();
        }

        private void launchIfNeeded() {
            PendingRequest request = getOwnedRequest();
            if (request == null || request.completed.get()) {
                detachSelf();
                return;
            }
            if (request.launched) {
                return;
            }
            request.launched = true;

            Activity activity = getActivity();
            if (activity == null || activity.isFinishing() || activity.isDestroyed()) {
                request.deliverOnce("");
                detachSelf();
                return;
            }

            List<Intent> candidates = buildPickerIntents(request.maxCount);
            for (int i = 0; i < candidates.size(); i++) {
                try {
                    startActivityForResult(candidates.get(i), REQUEST_CODE_PICK_IMAGES);
                    return;
                } catch (android.content.ActivityNotFoundException ignored) {
                    // Try the next permission-free system picker intent.
                } catch (Throwable t) {
                    request.deliverOnce("");
                    detachSelf();
                    return;
                }
            }
            request.deliverOnce("");
            detachSelf();
        }

        @Override
        public void onActivityResult(int requestCode, int resultCode, Intent data) {
            super.onActivityResult(requestCode, resultCode, data);
            if (requestCode != REQUEST_CODE_PICK_IMAGES) {
                return;
            }

            final PendingRequest request = getOwnedRequest();
            Activity activity = getActivity();
            if (request == null || resultCode != Activity.RESULT_OK || data == null || activity == null) {
                if (request != null) {
                    request.deliverOnce("");
                }
                detachSelf();
                return;
            }

            final List<Uri> uris = extractUris(data, request.maxCount);
            if (uris.isEmpty()) {
                request.deliverOnce("");
                detachSelf();
                return;
            }

            request.copying = true;
            final Context appContext = activity.getApplicationContext();
            Thread worker = new Thread(new Runnable() {
                @Override
                public void run() {
                    String joined = "";
                    try {
                        joined = stageSelectedUris(appContext.getContentResolver(), uris, request.outputDir, request.maxFileBytes);
                    } catch (Throwable ignored) {
                        joined = "";
                    }
                    if (request.completed.get()) {
                        deleteJoinedFiles(joined);
                    } else {
                        request.deliverOnce(joined);
                    }
                    detachSelf();
                }
            }, "ZEFeedbackPickerCopy");
            worker.setDaemon(true);
            worker.start();
        }

        @Override
        public void onDestroy() {
            super.onDestroy();
            Activity activity = getActivity();
            if (activity != null && activity.isChangingConfigurations()) {
                return;
            }
            PendingRequest request = getOwnedRequest();
            if (request != null && !request.copying) {
                request.deliverOnce("");
            }
        }

        private void detachSelf() {
            final Activity activity = getActivity();
            if (activity == null || activity.isDestroyed()) {
                return;
            }
            activity.runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    if (activity.isDestroyed() || !isAdded()) {
                        return;
                    }
                    try {
                        activity.getFragmentManager()
                                .beginTransaction()
                                .remove(PickerFragment.this)
                                .commitAllowingStateLoss();
                    } catch (Throwable ignored) {
                        // Best-effort cleanup after callback delivery.
                    }
                }
            });
        }
    }

    private static final class Api30Helper {
        static boolean hasPhotoPickerExtension() {
            return SdkExtensions.getExtensionVersion(Build.VERSION_CODES.R) >= 2;
        }
    }

    private static boolean supportsSystemPhotoPicker() {
        if (Build.VERSION.SDK_INT >= 33) {
            return true;
        }
        if (Build.VERSION.SDK_INT >= 30) {
            return Api30Helper.hasPhotoPickerExtension();
        }
        return false;
    }

    private static int queryPhotoPickerMaxLimit(int requestedMax) {
        try {
            Method method = MediaStore.class.getMethod("getPickImagesMaxLimit");
            Object result = method.invoke(null);
            if (result instanceof Integer) {
                int systemMax = (Integer) result;
                if (systemMax >= 1) {
                    return Math.min(requestedMax, systemMax);
                }
            }
        } catch (Throwable ignored) {
            // Fall back to requestedMax when compiled or run without getPickImagesMaxLimit.
        }
        return requestedMax;
    }

    private static List<Intent> buildPickerIntents(int maxCount) {
        List<Intent> intents = new ArrayList<Intent>(3);
        if (supportsSystemPhotoPicker()) {
            Intent photoPicker = new Intent(ACTION_PICK_IMAGES);
            photoPicker.setType("image/*");
            if (maxCount >= 2) {
                int clampedLimit = queryPhotoPickerMaxLimit(maxCount);
                // Android 13 throws IllegalArgumentException if EXTRA_PICK_IMAGES_MAX is less than 2.
                if (clampedLimit >= 2) {
                    photoPicker.putExtra(EXTRA_PICK_IMAGES_MAX, clampedLimit);
                }
            }
            intents.add(photoPicker);
        }

        Intent openDoc = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        openDoc.addCategory(Intent.CATEGORY_OPENABLE);
        openDoc.setType("image/*");
        openDoc.putExtra(Intent.EXTRA_MIME_TYPES, new String[]{"image/png", "image/jpeg", "image/webp", "image/heic"});
        if (maxCount > 1) {
            openDoc.putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
        }
        intents.add(openDoc);

        Intent getContent = new Intent(Intent.ACTION_GET_CONTENT);
        getContent.addCategory(Intent.CATEGORY_OPENABLE);
        getContent.setType("image/*");
        if (maxCount > 1) {
            getContent.putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
        }
        intents.add(getContent);
        return intents;
    }

    private static List<Uri> extractUris(Intent data, int maxCount) {
        List<Uri> results = new ArrayList<Uri>(maxCount);
        ClipData clipData = data.getClipData();
        if (clipData != null && clipData.getItemCount() > 0) {
            int count = Math.min(clipData.getItemCount(), maxCount);
            for (int i = 0; i < count; i++) {
                ClipData.Item item = clipData.getItemAt(i);
                if (item != null && item.getUri() != null) {
                    results.add(item.getUri());
                }
            }
            return results;
        }

        Uri single = data.getData();
        if (single != null) {
            results.add(single);
        }
        return results;
    }

    private static String stageSelectedUris(ContentResolver resolver, List<Uri> uris, String outputDirPath, long maxFileBytes) {
        File outputDir = new File(outputDirPath);
        if (!outputDir.exists() && !outputDir.mkdirs()) {
            return "";
        }

        StringBuilder joined = new StringBuilder();
        for (int i = 0; i < uris.size(); i++) {
            String staged = stageSingleUri(resolver, uris.get(i), outputDir, maxFileBytes);
            if (staged == null || staged.isEmpty()) {
                continue;
            }
            if (joined.length() > 0) {
                joined.append(PATH_RECORD_SEPARATOR);
            }
            joined.append(staged);
        }
        return joined.toString();
    }

    private static String stageSingleUri(ContentResolver resolver, Uri uri, File outputDir, long maxFileBytes) {
        String rawMime = resolver.getType(uri);
        String mime = rawMime != null ? rawMime.toLowerCase(Locale.ROOT) : "";
        boolean isPng = "image/png".equals(mime);
        int orientation = readExifOrientation(resolver, uri);
        boolean upright = orientation == ExifInterface.ORIENTATION_UNDEFINED
                || orientation == ExifInterface.ORIENTATION_NORMAL;

        // Only direct-copy upright PNGs; always re-encode JPEGs/WebP/HEIC through BitmapFactory
        // to strip GPS/camera EXIF metadata and enforce pixel dimension bounds.
        if (isPng && upright) {
            File directTarget = createUniqueFile(outputDir, "png");
            if (copyBounded(resolver, uri, directTarget, maxFileBytes)) {
                return directTarget.getAbsolutePath();
            }
            deleteQuietly(directTarget);
        }

        File normalizedTarget = createUniqueFile(outputDir, "jpg");
        if (decodeAndWriteNormalizedJpeg(resolver, uri, orientation, normalizedTarget, maxFileBytes)) {
            return normalizedTarget.getAbsolutePath();
        }
        deleteQuietly(normalizedTarget);
        return null;
    }

    private static void deleteJoinedFiles(String joined) {
        if (joined == null || joined.isEmpty()) {
            return;
        }
        String[] paths = joined.split(PATH_RECORD_SEPARATOR);
        for (int i = 0; i < paths.length; i++) {
            String path = paths[i];
            if (path != null && !path.isEmpty()) {
                deleteQuietly(new File(path));
            }
        }
    }

    private static int readExifOrientation(ContentResolver resolver, Uri uri) {
        if (Build.VERSION.SDK_INT < 24) {
            return ExifInterface.ORIENTATION_NORMAL;
        }
        InputStream stream = null;
        try {
            stream = resolver.openInputStream(uri);
            if (stream == null) {
                return ExifInterface.ORIENTATION_NORMAL;
            }
            ExifInterface exif = new ExifInterface(stream);
            return exif.getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL);
        } catch (Throwable ignored) {
            return ExifInterface.ORIENTATION_NORMAL;
        } finally {
            closeQuietly(stream);
        }
    }

    private static boolean copyBounded(ContentResolver resolver, Uri uri, File destination, long maxFileBytes) {
        InputStream input = null;
        FileOutputStream output = null;
        try {
            input = resolver.openInputStream(uri);
            if (input == null) {
                return false;
            }
            output = new FileOutputStream(destination);
            byte[] buffer = new byte[COPY_BUFFER_BYTES];
            long total = 0L;
            int read;
            while ((read = input.read(buffer)) != -1) {
                total += read;
                if (total > maxFileBytes) {
                    return false;
                }
                output.write(buffer, 0, read);
            }
            output.flush();
            return total > 0L;
        } catch (IOException | SecurityException ignored) {
            return false;
        } finally {
            closeQuietly(output);
            closeQuietly(input);
        }
    }

    private static boolean decodeAndWriteNormalizedJpeg(
            ContentResolver resolver,
            Uri uri,
            int orientation,
            File destination,
            long maxFileBytes) {
        BitmapFactory.Options bounds = new BitmapFactory.Options();
        bounds.inJustDecodeBounds = true;
        InputStream boundsStream = null;
        try {
            boundsStream = resolver.openInputStream(uri);
            if (boundsStream == null) {
                return false;
            }
            BitmapFactory.decodeStream(new BufferedInputStream(boundsStream), null, bounds);
        } catch (Throwable ignored) {
            return false;
        } finally {
            closeQuietly(boundsStream);
        }

        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) {
            return false;
        }

        BitmapFactory.Options decodeOpts = new BitmapFactory.Options();
        decodeOpts.inSampleSize = computeInSampleSize(bounds.outWidth, bounds.outHeight, MAX_NORMALIZED_DIMENSION);
        Bitmap decoded = null;
        Bitmap oriented = null;
        InputStream decodeStream = null;
        FileOutputStream output = null;
        try {
            decodeStream = resolver.openInputStream(uri);
            if (decodeStream == null) {
                return false;
            }
            decoded = BitmapFactory.decodeStream(new BufferedInputStream(decodeStream), null, decodeOpts);
            if (decoded == null) {
                return false;
            }
            oriented = applyExifOrientation(decoded, orientation);
            Bitmap toSave = oriented != null ? oriented : decoded;
            output = new FileOutputStream(destination);
            if (!toSave.compress(Bitmap.CompressFormat.JPEG, NORMALIZED_JPEG_QUALITY, output)) {
                return false;
            }
            output.flush();
            long length = destination.length();
            return length > 0L && length <= maxFileBytes;
        } catch (Throwable ignored) {
            return false;
        } finally {
            closeQuietly(output);
            closeQuietly(decodeStream);
            if (oriented != null && oriented != decoded) {
                oriented.recycle();
            }
            if (decoded != null) {
                decoded.recycle();
            }
        }
    }

    private static int computeInSampleSize(int width, int height, int maxDimension) {
        int longest = Math.max(width, height);
        int sample = 1;
        while ((longest / sample) > maxDimension) {
            sample *= 2;
        }
        return sample;
    }

    private static Bitmap applyExifOrientation(Bitmap source, int orientation) {
        Matrix matrix = new Matrix();
        switch (orientation) {
            case ExifInterface.ORIENTATION_FLIP_HORIZONTAL:
                matrix.setScale(-1f, 1f);
                break;
            case ExifInterface.ORIENTATION_ROTATE_180:
                matrix.setRotate(180f);
                break;
            case ExifInterface.ORIENTATION_FLIP_VERTICAL:
                matrix.setRotate(180f);
                matrix.postScale(-1f, 1f);
                break;
            case ExifInterface.ORIENTATION_TRANSPOSE:
                matrix.setRotate(90f);
                matrix.postScale(-1f, 1f);
                break;
            case ExifInterface.ORIENTATION_ROTATE_90:
                matrix.setRotate(90f);
                break;
            case ExifInterface.ORIENTATION_TRANSVERSE:
                matrix.setRotate(270f);
                matrix.postScale(-1f, 1f);
                break;
            case ExifInterface.ORIENTATION_ROTATE_270:
                matrix.setRotate(270f);
                break;
            default:
                return source;
        }
        return Bitmap.createBitmap(source, 0, 0, source.getWidth(), source.getHeight(), matrix, true);
    }

    private static File createUniqueFile(File outputDir, String extension) {
        String shortId = UUID.randomUUID().toString().replace("-", "").substring(0, 12);
        String name = "pick_" + System.currentTimeMillis() + "_" + shortId + "." + extension;
        return new File(outputDir, name);
    }

    private static void closeQuietly(java.io.Closeable closeable) {
        if (closeable == null) {
            return;
        }
        try {
            closeable.close();
        } catch (IOException ignored) {
        }
    }

    private static void deleteQuietly(File file) {
        if (file != null && file.exists()) {
            //noinspection ResultOfMethodCallIgnored
            file.delete();
        }
    }
}
