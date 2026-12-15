package local.deskbridge.mobile

import android.content.Context
import android.text.Editable
import android.text.SpannableStringBuilder
import android.text.InputType
import android.view.KeyEvent
import android.view.View
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputMethodManager

// IME composition stays in this small local editor. Only finalized commits leave
// the phone. No desktop clipboard replacement or remote surrounding-text reads.
class RemoteEditor(context: Context,private val commit: (String,Long)->Unit,private val sendKey: (Int,Boolean)->Unit): View(context) {
    constructor(context: Context,model: MobileModel):this(context,model::text,model::key)
    private fun tapKey(code: Int){sendKey(code,true);sendKey(code,false)}
    private val buffer=SpannableStringBuilder()
    private var composingRoute=0L
    private var route=0L
    init {isFocusable=true;isFocusableInTouchMode=true;contentDescription="DeskBridge remote keyboard editor"}
    fun route(value: Long){if(route!=value){route=value;cancelPending()}}
    fun cancelPending(){buffer.clear();(context.getSystemService(Context.INPUT_METHOD_SERVICE) as InputMethodManager).restartInput(this)}
    fun show(){requestFocus();post{(context.getSystemService(Context.INPUT_METHOD_SERVICE) as InputMethodManager).showSoftInput(this,InputMethodManager.SHOW_IMPLICIT)}}
    fun hide(){buffer.clear();(context.getSystemService(Context.INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(windowToken,0);clearFocus()}
    override fun onCheckIsTextEditor()=true
    override fun onCreateInputConnection(out: EditorInfo): InputConnection {
        out.inputType=InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
        out.imeOptions=EditorInfo.IME_ACTION_NONE or EditorInfo.IME_FLAG_NO_EXTRACT_UI or EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
        out.initialSelStart=0;out.initialSelEnd=0
        return object:BaseInputConnection(this,true) {
            override fun getEditable(): Editable=buffer
            override fun setComposingText(text: CharSequence?,newCursorPosition: Int): Boolean {
                if(buffer.isEmpty())composingRoute=route
                return super.setComposingText(text,newCursorPosition)
            }
            override fun commitText(text: CharSequence?,newCursorPosition: Int): Boolean {
                val target=if(buffer.isNotEmpty())composingRoute else route
                buffer.clear();commit(text?.toString() ?: "",target);return true
            }
            override fun finishComposingText(): Boolean {
                val text=buffer.toString();buffer.clear();if(text.isNotEmpty())commit(text,composingRoute);return true
            }
            override fun setComposingRegion(start: Int,end: Int): Boolean {
                // A previous remote commit cannot safely be edited by prediction.
                if(start<0||end>buffer.length)return false
                return super.setComposingRegion(start,end)
            }
            override fun deleteSurroundingText(beforeLength: Int,afterLength: Int): Boolean {
                if(buffer.isNotEmpty())return super.deleteSurroundingText(beforeLength,afterLength)
                repeat(beforeLength.coerceIn(0,32)){tapKey(8)};repeat(afterLength.coerceIn(0,32)){tapKey(46)};return true
            }
            override fun deleteSurroundingTextInCodePoints(beforeLength: Int,afterLength: Int)=if(buffer.isNotEmpty())super.deleteSurroundingTextInCodePoints(beforeLength,afterLength)else deleteSurroundingText(beforeLength,afterLength)
            override fun sendKeyEvent(event: KeyEvent): Boolean {
                val key=when(event.keyCode){KeyEvent.KEYCODE_DEL->8;KeyEvent.KEYCODE_FORWARD_DEL->46;KeyEvent.KEYCODE_ENTER->13;KeyEvent.KEYCODE_TAB->9;KeyEvent.KEYCODE_ESCAPE->27;KeyEvent.KEYCODE_DPAD_LEFT->37;KeyEvent.KEYCODE_DPAD_UP->38;KeyEvent.KEYCODE_DPAD_RIGHT->39;KeyEvent.KEYCODE_DPAD_DOWN->40;else->null}
                if(key!=null&&event.action in listOf(KeyEvent.ACTION_DOWN,KeyEvent.ACTION_UP)){sendKey(key,event.action==KeyEvent.ACTION_DOWN);return true}
                return false
            }
            override fun performEditorAction(actionCode: Int): Boolean {tapKey(13);return true}
        }
    }
}
