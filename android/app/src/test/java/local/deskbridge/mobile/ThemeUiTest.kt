package local.deskbridge.mobile

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.*
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createComposeRule
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],qualifiers="w840dp-h900dp")
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class ThemeUiTest {
    @get:Rule val rule=createComposeRule()
    private fun screenshot(name:String):Float {
        rule.waitForIdle();val image=rule.onNode(isDialog()).captureToImage();val pixels=image.toPixelMap()
        var total=0f;var count=0
        for(x in 1..8)for(y in 1..8){total+=pixels[pixels.width*x/10,pixels.height*y/10].luminance();count++}
        System.getProperty("deskbridge.screenshots")?.let {dir->java.io.File(dir).mkdirs();java.io.File(dir,"$name.png").outputStream().use{image.asAndroidBitmap().compress(android.graphics.Bitmap.CompressFormat.PNG,100,it)}}
        return total/count
    }
    @Test fun optionsDialogUsesDarkThemeAndExposesControls(){
        rule.setContent{MaterialTheme(colorScheme=MobileAppearance.colors(true)){ScrollAppearanceDialog(UiPreferences(),{}, {})}}
        rule.onNodeWithText("Dark").assertIsSelected();rule.onNodeWithText("Right-edge scroll strip").assertIsDisplayed();rule.onNodeWithText("Done").assertIsDisplayed()
        assertTrue(screenshot("options-dark")<.35f)
    }
    @Test fun switchingToLightUpdatesActualDialog(){
        rule.setContent {var p by remember{mutableStateOf(UiPreferences())};MaterialTheme(colorScheme=MobileAppearance.colors(MobileAppearance.dark(p.theme,false))){ScrollAppearanceDialog(p,{p=it},{})}}
        rule.onNodeWithText("Light").performClick();rule.onNodeWithText("Light").assertIsSelected();assertTrue(screenshot("options-light")>.5f)
    }
    private fun pairing(dark:Boolean) {
        val model=MobileModel(RuntimeEnvironment.getApplication(),object:PairingPersistence {
            override fun load():Pairing?=null
            override fun save(host:String,port:Int,code:String,identity:String):Pairing=error("Not invoked in layout test")
        })
        rule.setContent{MaterialTheme(colorScheme=MobileAppearance.colors(dark)){PairingDialog(model,{}, {})}}
        rule.onNodeWithText("Host hostname / private IPv4").assertIsDisplayed();rule.onNodeWithText("Mobile TCP port").assertIsDisplayed();rule.onNodeWithText("Mobile pairing code").assertIsDisplayed()
        val light=screenshot(if(dark)"pairing-dark" else "pairing-light");assertTrue(if(dark)light<.35f else light>.5f)
    }
    @Test fun pairingFieldsRenderInDarkTheme()=pairing(true)
    @Test fun pairingFieldsRenderInLightTheme()=pairing(false)
    private fun mainScreen(name:String) {
        val model=MobileModel(RuntimeEnvironment.getApplication(),object:PairingPersistence {
            override fun load()=Pairing("host",24873,"DB1."+"A".repeat(64)+"."+"B".repeat(64),"01234567-89ab-cdef-0123-456789abcdef")
            override fun save(host:String,port:Int,code:String,identity:String):Pairing=error("Not invoked")
        })
        rule.setContent{MaterialTheme(colorScheme=MobileAppearance.colors(true)){MobileScreen(model,true,{}, {}, {},UiPreferences(stripEnabled=true),true,{}, {})}}
        for(label in listOf("Left Click","Right Click","Capture","Paste","Show Keyboard","Page Up","Page Down","↕\nScroll"))rule.onNodeWithText(label).assertIsDisplayed()
        val image=rule.onRoot().captureToImage()
        System.getProperty("deskbridge.screenshots")?.let {dir->java.io.File(dir).mkdirs();java.io.File(dir,"$name.png").outputStream().use{image.asAndroidBitmap().compress(android.graphics.Bitmap.CompressFormat.PNG,100,it)}}
    }
    @Test fun expandedTrackpadAndStripRenderDark()=mainScreen("trackpad-expanded-dark")
    @Test @Config(qualifiers="w360dp-h780dp") fun foldedTrackpadControlsStayVisible()=mainScreen("trackpad-folded-dark")
}
