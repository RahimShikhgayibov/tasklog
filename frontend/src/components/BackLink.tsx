import { Link } from "react-router";
import { ChevronLeftIcon } from "./Icons";

/** Phone only: up to "Sahələr", from the pages that have no tab of their own. */
export function BackToAreas() {
  return (
    <Link to="/areas" className="text-link back-link">
      <ChevronLeftIcon size={16} /> Sahələr
    </Link>
  );
}
