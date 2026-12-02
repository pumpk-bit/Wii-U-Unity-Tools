/* The touch page: the switch, More, and what the page knows about the console. */
Demo.ready(function () {
	// ---- The switch shows one panel at a time.
	var buttons = document.getElementById("switch").getElementsByTagName("li");
	var panels = document.getElementsByClassName("panel");
	function show(index) {
		for (var i = 0; i < buttons.length; i++) {
			if (i === index) { Demo.add(buttons[i], "on"); Demo.add(panels[i], "on"); }
			else { Demo.remove(buttons[i], "on"); Demo.remove(panels[i], "on"); }
		}
	}
	for (var b = 0; b < buttons.length; b++) {
		(function (index) {
			Demo.button(buttons[index], function () { show(index); });
		})(b);
	}

	// ---- More opens the text after it.
	var more = document.getElementById("more");
	Demo.button(more, function () {
		Demo.add(more, "open");
		more.removeAttribute("tabindex");
	});

	// ---- Online or offline, and the console. wiiuEpub is only there on a console.
	var online = navigator.onLine;
	document.getElementsByClassName("online-block")[0].style.display = online ? "block" : "none";
	document.getElementsByClassName("offline-block")[0].style.display = online ? "none" : "block";

	var onConsole = typeof wiiuEpub !== "undefined";
	document.getElementById("platform").textContent = onConsole ? wiiuEpub.platform : "Not a Wii U";
	document.getElementById("region").textContent = onConsole ? wiiuEpub.region : "–";
	document.getElementById("language").textContent = onConsole ? wiiuEpub.language : "–";
});
