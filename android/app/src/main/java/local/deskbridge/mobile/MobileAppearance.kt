package local.deskbridge.mobile

import android.content.Context
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.ui.graphics.Color

enum class ThemeChoice { SYSTEM, DARK, LIGHT }
data class UiPreferences(
    val pointer: Float=1.5f,
    val scroll: Float=4f,
    val strip: Float=4f,
    val stripEnabled: Boolean=false,
    val theme: ThemeChoice=ThemeChoice.DARK,
    val pages: Float=.5f
) {
    fun normalized()=copy(pointer=if(pointer.isFinite())pointer.coerceIn(.5f,3f) else 1.5f,
        scroll=if(scroll.isFinite())scroll.coerceIn(.25f,12f) else 4f,
        strip=if(strip.isFinite())strip.coerceIn(.25f,12f) else 4f,
        pages=if(pages in PageNavigation.DISTANCES)pages else .5f)
}

// New, non-sensitive UI preferences only. Pairing files, identity and Keystore
// aliases remain untouched. Changes are committed at slider completion/dismissal.
class UiPreferencesStore(context: Context) {
    private val prefs=context.getSharedPreferences("deskbridge-mobile-ui",Context.MODE_PRIVATE)
    fun load(): UiPreferences=UiPreferences(
        pointer=prefs.getFloat("pointer",1.5f),scroll=prefs.getFloat("scroll",4f),strip=prefs.getFloat("strip",4f),
        stripEnabled=prefs.getBoolean("stripEnabled",false),
        theme=runCatching{ThemeChoice.valueOf(prefs.getString("theme","DARK")!!)}.getOrDefault(ThemeChoice.DARK),
        // A new key deliberately defaults old native-only preferences to 0.5x.
        // Leave the old integer "pages" untouched for an in-place rollback.
        pages=prefs.getFloat("navigationDistance",.5f)
    ).normalized()
    fun save(value: UiPreferences) {
        val p=value.normalized()
        prefs.edit().putFloat("pointer",p.pointer).putFloat("scroll",p.scroll).putFloat("strip",p.strip)
            .putBoolean("stripEnabled",p.stripEnabled).putString("theme",p.theme.name).putFloat("navigationDistance",p.pages).apply()
    }
}

object MobileAppearance {
    fun dark(choice: ThemeChoice,systemDark: Boolean)=when(choice){ThemeChoice.DARK->true;ThemeChoice.LIGHT->false;ThemeChoice.SYSTEM->systemDark}
    fun colors(dark: Boolean): ColorScheme=if(dark)darkColorScheme(
        primary=Color(0xFF7EDFD0),onPrimary=Color(0xFF00382F),
        secondary=Color(0xFFAACEC7),onSecondary=Color(0xFF163832),
        background=Color(0xFF0D171D),onBackground=Color(0xFFE0EAF0),
        surface=Color(0xFF121E25),onSurface=Color(0xFFE0EAF0),
        surfaceVariant=Color(0xFF23343E),onSurfaceVariant=Color(0xFFBDCCD5),outline=Color(0xFF6D858F)
    )else lightColorScheme(primary=Color(0xFF12685F),background=Color(0xFFF4F7F9))
    fun trackpad(dark: Boolean)=if(dark)Color(0xFF182B34) else Color(0xFFE2EBEF)
    fun border(dark: Boolean)=if(dark)Color(0xFF496773) else Color(0xFFC0D3D9)
    fun text(dark: Boolean)=if(dark)Color(0xFFD7E7EB) else Color(0xFF3D5C68)
    fun strip(dark: Boolean)=if(dark)Color(0xFF24444C) else Color(0xFFC9DDD9)
    fun stripText(dark: Boolean)=if(dark)Color(0xFFB4F1E5) else Color(0xFF164C43)
}

object ScrollStrip {
    const val WIDTH_DP=48.0
    fun hit(x: Double,width: Double,enabled: Boolean)=enabled&&width>0&&x>=maxOf(0.0,width-WIDTH_DP)&&x<=width
}
