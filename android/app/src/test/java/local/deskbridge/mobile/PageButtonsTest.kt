package local.deskbridge.mobile

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.*
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createComposeRule
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35])
class PageButtonsTest {
    @get:Rule val rule=createComposeRule()
    @Test fun buttonsDispatchCurrentDistanceAndDirection(){val e=mutableListOf<Pair<Boolean,Float>>();rule.setContent{MaterialTheme{PageButtons(true,.5f){up,n->e+=up to n}}};rule.onNodeWithText("Page Up").performClick();rule.onNodeWithText("Page Down").performClick();assertEquals(listOf(true to .5f,false to .5f),e)}
    @Test fun suspendedOrDisconnectedButtonsAreDisabled(){var sent=false;rule.setContent{MaterialTheme{PageButtons(false,.5f){_,_->sent=true}}};rule.onNodeWithText("Page Up").assertIsNotEnabled();rule.onNodeWithText("Page Down").assertIsNotEnabled();assertFalse(sent)}
    @Test fun holdDoesNotRepeatAndReleaseSendsOneAction(){var sent=0;rule.setContent{MaterialTheme{PageButtons(true,.5f){_,_->sent++}}};rule.onNodeWithText("Page Down").performTouchInput{down(center);advanceEventTime(1500);up()};rule.waitForIdle();assertEquals(1,sent)}
    @Test fun cancelledTouchSendsNothing(){var sent=0;rule.setContent{MaterialTheme{PageButtons(true,.5f){_,_->sent++}}};rule.onNodeWithText("Page Up").performTouchInput{down(center);cancel()};rule.waitForIdle();assertEquals(0,sent)}
    @Test fun disablingDuringPressCancelsNavigation(){var sent=0;val enabled=mutableStateOf(true);rule.setContent{MaterialTheme{PageButtons(enabled.value,.5f){_,_->sent++}}};rule.onNodeWithText("Page Up").performTouchInput{down(center)};rule.runOnIdle{enabled.value=false};rule.onNodeWithText("Page Up").performTouchInput{up()};rule.waitForIdle();assertEquals(0,sent)}
    @Test fun distanceSettingChangesOnlyPages(){var actual=UiPreferences();rule.setContent{var p by remember{mutableStateOf(UiPreferences())};MaterialTheme{ScrollAppearanceDialog(p,{p=it;actual=it},{})}};rule.onNodeWithText("0.25×").performScrollTo().performClick();rule.onNodeWithText("0.25×").assertIsSelected();assertEquals(UiPreferences(pages=.25f),actual)}
}
