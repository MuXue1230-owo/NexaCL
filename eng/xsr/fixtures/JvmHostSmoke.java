public final class JvmHostSmoke {
    private static native int checkCocoaThread();
    public static void main(String[] args) throws Exception {
        if (System.getenv("NEXA_JVM_CLASSPATH_PREFIX") != null)
            throw new AssertionError("Launcher classpath lease leaked into the game environment");
        String cocoaProbe = System.getProperty("nexa.cocoa.probe");
        if (cocoaProbe != null) {
            System.load(cocoaProbe);
            int pid = checkCocoaThread();
            if (pid <= 0 || !"1".equals(System.getenv("JAVA_STARTED_ON_FIRST_THREAD_" + pid))
                || !"Nexa JNI Smoke".equals(System.getenv("APP_NAME_" + pid)))
                throw new AssertionError("Cocoa first-thread contract failed");
            System.out.println("NEXA_JNI_COCOA_MAIN_THREAD");
        }
        switch (args[0]) {
            case "unicode":
                if (args.length != 8 || !args[1].equals("") || !args[2].equals("中文😀")
                    || !args[3].equals("--username") || !args[4].equals("小明_玩家") || !args[5].equals("--gameDir")
                    || !args[6].endsWith("中文 游戏实例") || !(args[7].endsWith("依赖 库") || args[7].endsWith("依赖 🌏 库")
                        || args[7].endsWith("游戏 🌏 100% #1.jar"))
                    || !"中文 游戏实例".equals(System.getProperty("nexa.name"))
                    || !args[6].equals(System.getProperty("java.library.path"))
                    || !args[7].equals(System.getProperty("java.class.path"))
                    || !java.nio.file.Files.isSameFile(java.nio.file.Paths.get("."), java.nio.file.Paths.get(args[6])))
                    throw new AssertionError("Unicode path, VM property or offline name changed");
                System.out.println("NEXA_JNI_UNICODE_OK");
                break;
            case "throw": throw new IllegalStateException("NEXA_JNI_EXCEPTION");
            case "exit": System.exit(7); break;
            case "wait":
                System.out.println("NEXA_JNI_WAITING");
                Thread.sleep(60000);
                break;
            default:
                if (args.length != 3 || !args[1].equals("") || !args[2].equals("中文😀"))
                    throw new AssertionError("argument roundtrip failed");
                if (!System.getProperty("nexa.fixture").equals("test value"))
                    throw new AssertionError("VM option missing");
                new Thread(() -> {
                    try { Thread.sleep(200); } catch (InterruptedException e) { throw new RuntimeException(e); }
                    System.out.println("NEXA_JNI_BACKGROUND_FINISHED");
                }).start();
                System.out.println("NEXA_JNI_MAIN_RETURNED");
                System.err.println("NEXA_JNI_STDERR");
        }
    }
}
