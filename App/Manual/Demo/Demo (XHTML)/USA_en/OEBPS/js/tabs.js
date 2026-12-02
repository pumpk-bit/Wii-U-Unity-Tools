/* The tabs of the touch page: one panel at a time. The chosen tab is kept while the manual is open. */
Demo.ready(function () {
	var tabs = document.getElementById("tabs").getElementsByTagName("li");
	var panels = document.getElementsByClassName("panel");

	function show(index) {
		for (var i = 0; i < tabs.length; i++) {
			if (i === index) { Demo.add(tabs[i], "on"); Demo.add(panels[i], "on"); }
			else { Demo.remove(tabs[i], "on"); Demo.remove(panels[i], "on"); }
		}
		Demo.keep("demo-tab", String(index));
	}

	for (var i = 0; i < tabs.length; i++) {
		(function (index) {
			Demo.button(tabs[index], function () { show(index); });
		})(i);
	}

	var kept = parseInt(Demo.kept("demo-tab"), 10);
	show(kept >= 0 && kept < tabs.length ? kept : 0);
});
