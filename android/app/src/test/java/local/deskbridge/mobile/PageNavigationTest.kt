package local.deskbridge.mobile

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class PageNavigationTest {
    private fun events(up:Boolean,pages:Float,route:Long=7L):List<JSONObject> {
        val result=mutableListOf<JSONObject>()
        assertEquals(if(pages<1)1 else pages.toInt(),PageNavigation.send(up,pages,route){result+=it;true})
        return result
    }
    @Test fun singlePageUsesNativeKeys(){assertEquals(33,events(true,1f)[0].getInt("Code"));assertEquals(34,events(false,1f)[0].getInt("Code"))}
    @Test fun wholeDistancesSendExactlyMatchedTaps(){for(up in listOf(true,false))for(n in listOf(1f,2f,3f,5f)){val e=events(up,n);assertEquals(n.toInt()*2,e.size);e.chunked(2).forEach{assertTrue(it[0].getBoolean("Down"));assertFalse(it[1].getBoolean("Down"));assertEquals(it[0].getInt("Code"),it[1].getInt("Code"))}}}
    @Test fun wholeDistancesRetainNativeSemantics(){for(p in events(false,5f)){assertEquals(setOf("Kind","Code","Down","Route"),p.keys().asSequence().toSet());assertEquals("mobile-key",p.getString("Kind"));assertEquals(34,p.getInt("Code"))}}
    @Test fun repeatedPressesNeverLeavePageKeyHeld(){val e=mutableListOf<JSONObject>();repeat(20){PageNavigation.send(it%2==0,5f,7){p->e+=p;true}};val held=mutableSetOf<Int>();for(p in e){if(p.getBoolean("Down"))assertTrue(held.add(p.getInt("Code")))else assertTrue(held.remove(p.getInt("Code")))};assertTrue(held.isEmpty());assertEquals(200,e.size)}
    @Test fun invalidDistanceSendsNothing(){for(n in listOf(0f,4f,6f,-1f,100f,Float.NaN,Float.POSITIVE_INFINITY)){var sent=false;try{PageNavigation.send(true,n,1){sent=true;true};fail("Must reject") }catch(_:IllegalArgumentException){};assertFalse(sent)}}
    @Test fun rejectedConnectionDoesNotQueueRemainingPages(){var calls=0;assertEquals(0,PageNavigation.send(false,5f,1){calls++;false});assertEquals(1,calls)}
    @Test fun interruptionDuringKeyPairStopsImmediately(){var calls=0;assertEquals(0,PageNavigation.send(true,5f,1){++calls==1});assertEquals(2,calls)}
    @Test fun disconnectAfterCompletePageDoesNotReplay(){var calls=0;assertEquals(1,PageNavigation.send(true,5f,1){++calls<=2});assertEquals(3,calls);assertEquals(2,events(false,1f,2).size)}
    @Test fun routeIsPinnedAcrossAllPagesEvenIfDestinationChanges(){var current=7L;val e=mutableListOf<JSONObject>();PageNavigation.send(false,5f,current){e+=it;current=8;true};assertEquals(8,current);assertTrue(e.all{it.getLong("Route")==7L});assertTrue(events(true,.5f,current).all{it.getLong("Route")==8L})}
    @Test fun destinationSwitchRejectsStalePagesWithoutMisrouting(){var active=1L;val accepted=mutableListOf<JSONObject>();PageNavigation.send(true,3f,active){if(it.getLong("Route")==active){accepted+=it;if(accepted.size==2)active=2;true}else false};assertEquals(2,accepted.size);assertEquals(listOf(true,false),accepted.map{it.getBoolean("Down")});assertTrue(events(false,.5f,active).all{it.getLong("Route")==2L})}
    @Test fun fractionsSendOneVerticalWheelEventEach(){for(n in listOf(.25f,.5f,.75f))for(up in listOf(true,false)){val p=events(up,n).single();assertEquals("mobile-wheel",p.getString("Kind"));assertEquals(0,p.getInt("Code"));assertEquals((960*n).toInt()*(if(up)1 else -1),p.getInt("Data"));assertEquals(setOf("Kind","Code","Data","Route"),p.keys().asSequence().toSet())}}
    @Test fun fractionalDirectionIsOppositeAndMonotonic(){val amounts=listOf(.25f,.5f,.75f).map{events(true,it).single().getInt("Data")};assertEquals(listOf(240,480,720),amounts);for(n in listOf(.25f,.5f,.75f))assertEquals(-events(true,n).single().getInt("Data"),events(false,n).single().getInt("Data"))}
    @Test fun fractionalWheelStaysWithinExistingHostLimits(){for(n in listOf(.25f,.5f,.75f)){val p=events(false,n).single();assertTrue(kotlin.math.abs(p.getInt("Data")) in 1..2400)}}
    @Test fun repeatedFractionalPressesHaveNoHiddenRepeats(){val e=mutableListOf<JSONObject>();repeat(20){PageNavigation.send(false,.5f,7){p->e+=p;true}};assertEquals(20,e.size);assertEquals(-9600,e.sumOf{it.getInt("Data")});assertTrue(e.none{it.has("Down")})}
    @Test fun rejectedFractionCannotReplayOnNewDestination(){var calls=0;assertEquals(0,PageNavigation.send(false,.5f,7){calls++;false});assertEquals(1,calls);assertEquals(8L,events(true,.5f,8).single().getLong("Route"))}
    @Test fun navigationIsIndependentOfGestureSensitivities(){val low=UiPreferences(pointer=.5f,scroll=.25f,strip=.25f);val high=UiPreferences(pointer=3f,scroll=12f,strip=12f);assertEquals(events(false,low.pages).single().toString(),events(false,high.pages).single().toString())}
    @Test fun simulatedLongContentMovesBoundedlyWithoutExtraActions(){var position=20000;val start=position;repeat(10){PageNavigation.send(false,.5f,7){position-=it.getInt("Data");true}};assertEquals(start+4800,position);repeat(10){PageNavigation.send(true,.5f,7){position-=it.getInt("Data");true}};assertEquals(start,position)}
}
