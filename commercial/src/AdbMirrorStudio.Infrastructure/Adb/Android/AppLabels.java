package studio.adb.labels;

import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.os.Looper;
import android.util.Base64;

import java.nio.charset.StandardCharsets;

// Build app-labels.jar with javac --release 8 against android.jar, then D8 --min-api 21.
public final class AppLabels {
    private AppLabels() {
    }

    public static void main(String[] args) {
        int status = 1;
        try {
            Looper.prepareMainLooper();
            // Use the bundled scrcpy server's shell context for ROM compatibility.
            Class.forName("com.genymobile.scrcpy.Workarounds").getMethod("apply").invoke(null);
            Context context = (Context) Class.forName("com.genymobile.scrcpy.FakeContext").getMethod("get").invoke(null);
            boolean includeSystemApps = args.length > 0 && "all".equals(args[0]);
            PackageManager packages = context.getPackageManager();
            for (ApplicationInfo app : packages.getInstalledApplications(0)) {
                if (!includeSystemApps && (app.flags & ApplicationInfo.FLAG_SYSTEM) != 0) {
                    continue;
                }
                try {
                    String label = packages.getApplicationLabel(app).toString().trim();
                    if (!label.isEmpty() && !label.equals(app.packageName)) {
                        String encoded = Base64.encodeToString(label.getBytes(StandardCharsets.UTF_8), Base64.NO_WRAP);
                        System.out.println("label\t" + app.packageName + "\t" + encoded);
                    }
                } catch (RuntimeException ignored) {
                    // One broken or disappearing resource should not hide the rest of the list.
                }
            }
            status = 0;
        } catch (Exception | LinkageError error) {
            error.printStackTrace(System.err);
        } finally {
            System.exit(status);
        }
    }
}
