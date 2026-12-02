/*
 * Shared by every page of this demo.
 * ES5 only: the console's browser is WebKit from 2012, so no let, const, arrow functions or classList.
 */
var Demo = {
	has: function (el, name) {
		return (" " + el.className + " ").indexOf(" " + name + " ") >= 0;
	},
	add: function (el, name) {
		if (!Demo.has(el, name)) el.className = el.className ? el.className + " " + name : name;
	},
	remove: function (el, name) {
		el.className = (" " + el.className + " ").replace(" " + name + " ", " ").replace(/^\s+|\s+$/g, "");
	},

	/*
	 * The pressed look: the class "down" while a finger or the mouse is on the element.
	 * A touch on the GamePad sends touchstart and touchend; a PC browser sends mousedown and mouseup.
	 */
	press: function (el) {
		function down() { Demo.add(el, "down"); }
		function up() { Demo.remove(el, "down"); }
		el.addEventListener("touchstart", down, false);
		el.addEventListener("touchend", up, false);
		el.addEventListener("touchcancel", up, false);
		el.addEventListener("mousedown", down, false);
		el.addEventListener("mouseup", up, false);
		el.addEventListener("mouseout", up, false);
	},

	/* The pressed look for every element with a class. */
	pressAll: function (name) {
		var list = document.getElementsByClassName(name);
		for (var i = 0; i < list.length; i++) Demo.press(list[i]);
	},

	/*
	 * A button that isn't a link. It needs tabindex="0" so the D-pad can select it;
	 * A then sends the Enter key (keyCode 13). A link gets both by itself.
	 */
	button: function (el, action) {
		Demo.press(el);
		el.addEventListener("click", function (e) { action.call(el, e); }, false);
		el.addEventListener("keyup", function (e) { if (e.keyCode === 13) action.call(el, e); }, false);
	},

	/* sessionStorage keeps a value while the manual is open. It can be missing: then nothing is kept. */
	keep: function (key, value) {
		try { sessionStorage.setItem(key, value); } catch (e) { }
	},
	kept: function (key) {
		try { return sessionStorage.getItem(key); } catch (e) { return null; }
	},

	ready: function (fn) {
		document.addEventListener("DOMContentLoaded", fn, false);
	}
};

/* Every page: links and buttons with the class "push" get the pressed look. */
Demo.ready(function () { Demo.pressAll("push"); });
