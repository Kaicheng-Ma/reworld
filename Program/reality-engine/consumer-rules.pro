# Unity finds this static facade by its JVM name via JNI.
-keep class edu.dku.reworld.reality.NativeBridge { public static java.lang.String request(java.lang.String, java.lang.String); }
