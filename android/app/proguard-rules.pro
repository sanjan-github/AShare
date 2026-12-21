# Keep AndroidX / Compose / ZXing runtime entry points intact if minification is enabled later.
-keep class com.ashare.app.** { *; }
-keepclassmembers class com.ashare.app.** { *; }
-dontwarn com.journeyapps.barcodescanner.**
