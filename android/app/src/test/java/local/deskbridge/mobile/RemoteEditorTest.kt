package local.deskbridge.mobile

import android.content.Context
import android.view.inputmethod.EditorInfo
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk=[35],manifest=Config.NONE)
class RemoteEditorTest {
    private val commits=mutableListOf<Pair<String,Long>>()
    private val keys=mutableListOf<Pair<Int,Boolean>>()
    private fun editor()=RemoteEditor(RuntimeEnvironment.getApplication() as Context,{s,r->commits+=s to r},{k,d->keys+=k to d}).also {it.route(7)}
    @Test fun compositionDoesNotLeakUntilCommit(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.setComposingText("h",1);c.setComposingText("hello",1);assertTrue(commits.isEmpty());c.commitText("hello",1);c.finishComposingText();assertEquals(listOf("hello" to 7L),commits)}
    @Test fun finishCompositionCommitsExactlyOnce(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.setComposingText("日本語",1);c.finishComposingText();c.finishComposingText();assertEquals(listOf("日本語" to 7L),commits)}
    @Test fun destinationChangeDiscardsPendingComposition(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.setComposingText("old account",1);e.route(8);c.finishComposingText();assertTrue(commits.isEmpty())}
    @Test fun compositionDeletionRemainsLocal(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.setComposingText("abc",1);c.deleteSurroundingText(1,0);assertTrue(keys.isEmpty());assertTrue(commits.isEmpty())}
    @Test fun remoteBackspaceUsesBalancedKeyEvents(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.deleteSurroundingText(1,0);assertEquals(listOf(8 to true,8 to false),keys)}
    @Test fun enterUsesBalancedKeyEvents(){val e=editor();e.onCreateInputConnection(EditorInfo()).performEditorAction(EditorInfo.IME_ACTION_DONE);assertEquals(listOf(13 to true,13 to false),keys)}
    @Test fun committedEmojiIsOneTextEvent(){val e=editor();e.onCreateInputConnection(EditorInfo()).commitText("😀",1);assertEquals(listOf("😀" to 7L),commits);assertTrue(keys.isEmpty())}
    @Test fun refusesRewritingPreviouslyDeliveredText(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.commitText("hello",1);assertFalse(c.setComposingRegion(0,5));assertEquals(1,commits.size)}
    @Test fun lifecycleCancellationDiscardsComposition(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.setComposingText("unfinished",1);e.cancelPending();c.finishComposingText();assertTrue(commits.isEmpty())}
    @Test fun codePointDeletionNeverCommitsHalfASurrogate(){val e=editor();val c=e.onCreateInputConnection(EditorInfo());c.setComposingText("😀",1);c.deleteSurroundingTextInCodePoints(1,0);c.finishComposingText();for((s,_) in commits)assertTrue(s.isEmpty()||s=="😀")}
}
