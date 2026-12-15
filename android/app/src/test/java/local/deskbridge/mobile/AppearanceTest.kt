package local.deskbridge.mobile

import android.content.Context
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],manifest=Config.NONE)
class AppearanceTest {
    private val context get()=RuntimeEnvironment.getApplication() as Context
    private fun contrast(a:Color,b:Color):Double{val x=a.luminance().toDouble();val y=b.luminance().toDouble();return (maxOf(x,y)+.05)/(minOf(x,y)+.05)}
    @Test fun defaultsAreDarkAndFasterWithoutEnablingStrip(){val p=UiPreferencesStore(context).load();assertEquals(ThemeChoice.DARK,p.theme);assertEquals(4f,p.scroll);assertEquals(4f,p.strip);assertEquals(1.5f,p.pointer);assertFalse(p.stripEnabled)}
    @Test fun explicitThemeOverridesSystem(){assertTrue(MobileAppearance.dark(ThemeChoice.DARK,false));assertFalse(MobileAppearance.dark(ThemeChoice.LIGHT,true))}
    @Test fun systemThemeFollowsSystem(){assertTrue(MobileAppearance.dark(ThemeChoice.SYSTEM,true));assertFalse(MobileAppearance.dark(ThemeChoice.SYSTEM,false))}
    @Test fun darkPaletteSurfacesAreDark(){val c=MobileAppearance.colors(true);assertTrue(c.background.luminance()<.05);assertTrue(c.surface.luminance()<.05);assertTrue(MobileAppearance.trackpad(true).luminance()<.05)}
    @Test fun lightPaletteRemainsLight(){assertTrue(MobileAppearance.colors(false).background.luminance()>.8);assertTrue(MobileAppearance.trackpad(false).luminance()>.7)}
    @Test fun trackpadAndStripTextHaveReadableContrast(){for(d in listOf(true,false)){assertTrue(contrast(MobileAppearance.text(d),MobileAppearance.trackpad(d))>=4.5);assertTrue(contrast(MobileAppearance.stripText(d),MobileAppearance.strip(d))>=4.5)}}
    @Test fun controlsAndStatusHaveReadableContrast(){for(d in listOf(true,false)){val c=MobileAppearance.colors(d);assertTrue(contrast(c.onSurface,c.surface)>=4.5);assertTrue(contrast(c.onBackground,c.background)>=4.5);assertTrue(contrast(c.onPrimary,c.primary)>=4.5)}}
    @Test fun preferencesPersistIndependently(){val p=UiPreferences(pointer=2f,scroll=7f,strip=3f,stripEnabled=true,theme=ThemeChoice.LIGHT);UiPreferencesStore(context).save(p);assertEquals(p,UiPreferencesStore(context).load())}
    @Test fun uiPreferencesNeverTouchPairingFile(){val file=java.io.File(context.noBackupFilesDir,"mobile-pairing.enc");val bytes=byteArrayOf(1,9,8,3,7);file.writeBytes(bytes);UiPreferencesStore(context).save(UiPreferences(scroll=8f));assertArrayEquals(bytes,file.readBytes())}
    @Test fun unknownThemeFallsBackToDark(){context.getSharedPreferences("deskbridge-mobile-ui",Context.MODE_PRIVATE).edit().putString("theme","UNKNOWN").commit();assertEquals(ThemeChoice.DARK,UiPreferencesStore(context).load().theme)}
    @Test fun invalidSensitivityIsSafelyNormalized(){val p=UiPreferences(pointer=Float.NaN,scroll=Float.POSITIVE_INFINITY,strip=-100f).normalized();assertEquals(1.5f,p.pointer);assertEquals(4f,p.scroll);assertEquals(.25f,p.strip)}
    @Test fun upgradingOldPreferencesKeepsValuesAndDefaultsToHalfPage(){context.getSharedPreferences("deskbridge-mobile-ui",Context.MODE_PRIVATE).edit().putFloat("pointer",2f).putFloat("scroll",7f).putFloat("strip",3f).putBoolean("stripEnabled",true).putString("theme","LIGHT").putInt("pages",5).commit();assertEquals(UiPreferences(2f,7f,3f,true,ThemeChoice.LIGHT,.5f),UiPreferencesStore(context).load())}
    @Test fun pageDistancesPersist(){for(n in PageNavigation.DISTANCES){UiPreferencesStore(context).save(UiPreferences(pages=n));assertEquals(n,UiPreferencesStore(context).load().pages)}}
    @Test fun invalidPageDistanceDefaultsToHalf(){assertEquals(.5f,UiPreferences(pages=4f).normalized().pages)}
    @Test fun savingFractionsPreservesOldRollbackPreference(){val old=context.getSharedPreferences("deskbridge-mobile-ui",Context.MODE_PRIVATE);old.edit().putInt("pages",3).commit();UiPreferencesStore(context).save(UiPreferences(pages=.75f));assertEquals(3,old.getInt("pages",0));assertEquals(.75f,UiPreferencesStore(context).load().pages)}
}
