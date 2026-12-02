(function () {
    'use strict';
    var now = null;

    function add(to, name, className) {
        var element = document.createElement(name);
        if (className) element.className = className;
        to.appendChild(element);
        return element;
    }

    function stop() {
        if (!now) return;
        var old = now;
        now = null;
        clearInterval(old.timer);
        try { old.video.pause(); } catch (e) { }
        old.box.removeChild(old.video);
        old.box.removeChild(old.bar);
        old.box.className = 'video';
    }

    function toggle() {
        if (now.video.paused) now.video.play();
        else now.video.pause();
    }

    function start(box) {
        stop();
        // The console's browser crashes at load() and play() of a video without any attribute: it looks for data-youtube-id in a list that isn't there.
        var video = add(box, 'video', 'movie');
        var bar = add(box, 'div', 'controls');
        var sign = add(bar, 'span', 'sign');
        var line = add(bar, 'div', 'line');
        var done = add(line, 'div', 'done');
        // On the console they're files beside the manual: which of the places has it depends on where the game is.
        var places = box.getAttribute('data-video').split(' ');
        var mine = now = { box: box, video: video, bar: bar, timer: 0 };
        function fail() {
            if (now !== mine) return;
            stop();
            box.className = 'video failed';
        }
        function show() {
            sign.className = video.paused ? 'sign' : 'sign pause';
            if (video.duration) done.style.width = 100 * video.currentTime / video.duration + '%';
        }
        video.addEventListener('error', fail, false);
        video.addEventListener('ended', function () { if (now === mine) stop(); }, false);
        bar.addEventListener('click', function (e) {
            e.stopPropagation();
            var area = line.getBoundingClientRect();
            if (e.clientX < area.left - 8 || !video.duration) toggle();
            else try { video.currentTime = Math.max(0, Math.min(1, (e.clientX - area.left) / area.width)) * video.duration; } catch (x) { }
            show();
        }, false);
        mine.timer = setInterval(show, 200);
        box.className = 'video playing';
        for (var i = 0; i < places.length; i++) {
            var source = add(video, 'source');
            if (i === places.length - 1) source.addEventListener('error', fail, false);
            source.src = places[i];
        }
        video.load();
        video.play();
    }

    function ready(box) {
        function press() {
            if (now && now.box === box) toggle();
            else start(box);
        }
        box.addEventListener('click', press, false);
        box.addEventListener('keyup', function (e) { if (e.keyCode === 13) press(); }, false);
    }

    document.addEventListener('DOMContentLoaded', function () {
        var boxes = document.querySelectorAll('.video');
        for (var i = 0; i < boxes.length; i++) ready(boxes[i]);
    }, false);
})();
