# Executed as a builtin in an isolated module namespace. The runtime supplies
# SkipTest so its exception identity participates in native exception matching.


def skip(reason):
    def decorate(test):
        if not isinstance(test, type):
            def skipped(*args, **kwargs):
                raise SkipTest(reason)
            skipped.__name__ = test.__name__
            skipped.__wrapped__ = test
            test = skipped
        test.__unittest_skip__ = True
        test.__unittest_skip_why__ = reason
        return test

    return decorate


def _exception_type(expected):
    if isinstance(expected, tuple):
        return all(_exception_type(item) for item in expected)
    return isinstance(expected, type) and issubclass(expected, BaseException)


class _Raises:
    def __init__(self, case, expected, msg):
        if not _exception_type(expected):
            raise TypeError("assertRaises() arg 1 must be an exception type or tuple of exception types")
        self.case = case
        self.expected = expected
        self.msg = msg
        self.callable_name = None

    def __enter__(self):
        return self

    def __exit__(self, kind, value, trace):
        if kind is None:
            name = getattr(self.expected, "__name__", None) or str(self.expected)
            message = name + " not raised"
            if self.callable_name is not None:
                message += " by " + self.callable_name
            self.case._fail(message, self.msg)
        if not isinstance(value, self.expected):
            return False
        self.exception = value
        return True


class TestCase:
    failureException = AssertionError
    longMessage = True

    def __init__(self, methodName="runTest"):
        self._testMethodName = methodName

    def id(self):
        cls = type(self)
        return cls.__module__ + "." + cls.__qualname__ + "." + self._testMethodName

    def __str__(self):
        return self._testMethodName + " (" + self.id() + ")"

    def setUp(self):
        pass

    def tearDown(self):
        pass

    def skipTest(self, reason):
        raise SkipTest(reason)

    def fail(self, msg=None):
        raise self.failureException(msg)

    def _fail(self, standard, msg):
        if not self.longMessage:
            self.fail(msg or standard)
        self.fail(standard if msg is None else standard + " : " + str(msg))

    def assertEqual(self, first, second, msg=None):
        if not first == second:
            self._fail(repr(first) + " != " + repr(second), msg)

    def assertNotEqual(self, first, second, msg=None):
        if not first != second:
            self._fail(repr(first) + " == " + repr(second), msg)

    def assertTrue(self, expr, msg=None):
        if not expr:
            self._fail(repr(expr) + " is not true", msg)

    def assertFalse(self, expr, msg=None):
        if expr:
            self._fail(repr(expr) + " is not false", msg)

    def assertIs(self, expr1, expr2, msg=None):
        if expr1 is not expr2:
            self._fail(repr(expr1) + " is not " + repr(expr2), msg)

    def assertIsNot(self, expr1, expr2, msg=None):
        if expr1 is expr2:
            self._fail("unexpectedly identical: " + repr(expr1), msg)

    def assertIsNone(self, obj, msg=None):
        if obj is not None:
            self._fail(repr(obj) + " is not None", msg)

    def assertIsNotNone(self, obj, msg=None):
        if obj is None:
            self._fail("unexpectedly None", msg)

    def assertIn(self, member, container, msg=None):
        if member not in container:
            self._fail(repr(member) + " not found in " + repr(container), msg)

    def assertNotIn(self, member, container, msg=None):
        if member in container:
            self._fail(repr(member) + " unexpectedly found in " + repr(container), msg)

    def assertAlmostEqual(self, first, second, places=None, msg=None, delta=None):
        if first == second:
            return
        if delta is not None and places is not None:
            raise TypeError("specify delta or places not both")
        diff = abs(first - second)
        if delta is None:
            if places is None:
                places = 7
            if round(diff, places) == 0:
                return
            tolerance = repr(places) + " places"
        else:
            if diff <= delta:
                return
            tolerance = repr(delta) + " delta"
        self._fail(repr(first) + " != " + repr(second) + " within " + tolerance + " (" + repr(diff) + " difference)", msg)

    def assertNotAlmostEqual(self, first, second, places=None, msg=None, delta=None):
        if delta is not None and places is not None:
            raise TypeError("specify delta or places not both")
        diff = abs(first - second)
        if delta is None:
            if places is None:
                places = 7
            if not first == second and round(diff, places) != 0:
                return
            tolerance = repr(places) + " places"
        else:
            if not first == second and diff > delta:
                return
            tolerance = repr(delta) + " delta (" + repr(diff) + " difference)"
        self._fail(repr(first) + " == " + repr(second) + " within " + tolerance, msg)

    def assertRaises(self, expected_exception, *args, **kwargs):
        if not args:
            msg = kwargs.pop("msg", None)
            if kwargs:
                raise TypeError("unexpected keyword argument to assertRaises()")
            return _Raises(self, expected_exception, msg)
        context = _Raises(self, expected_exception, None)
        function = args[0]
        context.callable_name = getattr(function, "__name__", None) or str(function)
        with context:
            function(*args[1:], **kwargs)
